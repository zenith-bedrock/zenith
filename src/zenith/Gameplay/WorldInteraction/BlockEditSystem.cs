using System.Collections.Generic;
using System.Collections.Immutable;
using System.Runtime.InteropServices;
using Zenith.Event;
using Zenith.Gameplay.Policy;
using Zenith.Gameplay.Runtime;
using Zenith.Player;
using Zenith.World;
using Zenith.Gameplay.Inventory;
using Zenith.Gameplay.Replication;
using Zenith.Gameplay.Survival;

namespace Zenith.Gameplay.WorldInteraction;

/// <summary>
/// Applies authorized <see cref="BlockEditIntent"/> mutations and replicates UpdateBlock outcomes.
/// Dig authorization is prepared beforehand by <see cref="BlockDigSystem"/>.
/// </summary>
[GameSystem("block-edit")]
sealed class BlockEditSystem : IGameSystem
{
    private readonly PlayerManager _players;
    private readonly List<(int X, int Y, int Z, int BlockRuntimeId)> _updatesScratch = new();
    private readonly List<(int X, int Y, int Z, int BlockRuntimeId)> _joinerSubsetScratch = new();
    private readonly World.World _world;
    private readonly ItemDurability _durability;
    private readonly List<BlockWrite> _extra = new();
    private readonly List<BlockCellChange> _cells = new();
    private readonly List<BlockDrop> _rolled = new();
    private readonly Random _random = new();
    private readonly BlockEditPolicies _policies;
    private readonly EventBus? _events;
    private int _appliedId;
    private ulong _tick;
    private long _nextOperation;

    /// <param name="policies">The vetoes consulted before an edit; none means nothing can refuse (composition always supplies the permission policy).</param>
    /// <param name="events">Where the applied-edit fact is published; none means nobody is told.</param>
    public BlockEditSystem(
        PlayerManager players, World.World world, ItemDurability durability,
        BlockEditPolicies? policies = null, EventBus? events = null)
    {
        _players = players;
        _world = world;
        _durability = durability;
        _policies = policies ?? new BlockEditPolicies();
        _events = events;
    }

    public void Tick(GameClock clock, IReadOnlyList<global::Zenith.Player.Player> online)
    {
        if (online.Count == 0) return;

        _tick = clock.CurrentTick;
        var updates = _updatesScratch;
        updates.Clear();
        foreach (var player in online)
        {
            while (player.Intents.TryConsumeBlockEdit(out var edit))
            {
                // The online list is captured once per tick. A disconnect can remove a player
                // after that snapshot; its queued client edit must not mutate world state.
                if (!player.IsInGame || player.IsDead) continue;
                if (edit.SwingOnApply is { } swing)
                    PlayerVisibility.RelaySwingArm(player, online, swingSource: swing);
                _extra.Clear();
                if (edit.IsToggle)
                {
                    if (ApplyToggle(player, edit))
                        foreach (var write in _extra) updates.Add((write.X, write.Y, write.Z, write.BlockRuntimeId));
                    continue;
                }

                if (edit.IsTill)
                {
                    if (ApplyTill(player, edit, online))
                        updates.Add((edit.X, edit.Y, edit.Z, _appliedId));
                    continue;
                }

                if (edit.IsCampfireUse)
                {
                    if (ApplyCampfireUse(player, edit, online))
                        updates.Add((edit.X, edit.Y, edit.Z, _appliedId));
                    continue;
                }

                if (edit.IsTrample)
                {
                    if (ApplyTrample(player, edit))
                        updates.Add((edit.X, edit.Y, edit.Z, _appliedId));
                    continue;
                }

                if (ApplyEdit(player, edit, clock, online))
                {
                    updates.Add((edit.X, edit.Y, edit.Z, _appliedId));
                    foreach (var write in _extra) updates.Add((write.X, write.Y, write.Z, write.BlockRuntimeId));
                }
            }
        }

        if (updates.Count > 0)
        {
            var joinerSubset = _joinerSubsetScratch;
            foreach (var peer in online)
            {
                // InGame peers always; joiners who already Know the column get live
                // UpdateBlock during PreSpawn/SpawnResponse (§14).
                if (peer.IsInGame)
                {
                    peer.Client.World.PublishUpdateBlocks(updates);
                    continue;
                }

                joinerSubset.Clear();
                for (var i = 0; i < updates.Count; i++)
                {
                    var u = updates[i];
                    var cx = PlayerChunkTracker.BlockToChunk(u.X);
                    var cz = PlayerChunkTracker.BlockToChunk(u.Z);
                    if (peer.Chunks.Knows(cx, cz))
                        joinerSubset.Add(u);
                }

                if (joinerSubset.Count > 0)
                    peer.Client.World.PublishUpdateBlocks(joinerSubset);
            }
        }

    }

    /// <returns>True when the world mutation was applied (peers need UpdateBlock).</returns>
    private bool ApplyEdit(
        global::Zenith.Player.Player player,
        in BlockEditIntent edit,
        GameClock clock,
        IReadOnlyList<global::Zenith.Player.Player> online)
    {
        if (!edit.IsInWorldBounds())
            return false;

        if (!IsWithinReach(player, edit.X, edit.Y, edit.Z))
        {
            // DigAuthorized Predict already cleared dig lock — still StopCrack on break reject (§27).
            if (edit.BlockRuntimeId == World.World.AirRuntimeId)
                RejectBreakToBreaker(player, online, edit.X, edit.Y, edit.Z);
            else
                ResyncCellToBreaker(player, edit.X, edit.Y, edit.Z);
            return false;
        }

        var applied = edit.BlockRuntimeId != World.World.AirRuntimeId
            ? TryPlace(player, edit, online)
            : TryBreak(player, edit, clock, online);
        if (!applied) return false;

        return true;
    }

    /// <summary>A refused placement: the placer's client gets the cell's real state back.</summary>
    private bool RejectPlace(global::Zenith.Player.Player player, in BlockEditIntent edit)
    {
        ResyncCellToBreaker(player, edit.X, edit.Y, edit.Z);
        return false;
    }

    /// <summary>A refused break: stop the crack, drop the dig target, and resync the cell.</summary>
    private bool RejectBreak(global::Zenith.Player.Player player, IReadOnlyList<global::Zenith.Player.Player> online, in BlockEditIntent edit, string? reason = null)
    {
        if (reason is not null)
            player.World.Logger?.Debug($"{reason} for {player.Username} @ {edit.X},{edit.Y},{edit.Z}");
        RejectBreakToBreaker(player, online, edit.X, edit.Y, edit.Z);
        return false;
    }

    private bool TryPlace(global::Zenith.Player.Player player, in BlockEditIntent edit, IReadOnlyList<global::Zenith.Player.Player> online)
    {
        if (!Blocks.IsPlaceable(edit.BlockRuntimeId) &&
            Blocks.Catalog.KindOf(edit.BlockRuntimeId) != BlockKind.DoubleSlab)
            return RejectPlace(player, edit);

        var existing = _world.GetBlock(edit.X, edit.Y, edit.Z);
        if (!BlockShapes.CanPlace(_world, edit.X, edit.Y, edit.Z, edit.BlockRuntimeId, existing))
            return RejectPlace(player, edit);
        if (!Blocks.IsChest(edit.BlockRuntimeId) &&
            !BlockShapes.CanExist(_world, edit.X, edit.Y, edit.Z, edit.BlockRuntimeId))
            return RejectPlace(player, edit);

        // Body / peer obstruction before consume — avoid self-trap and hotbar steal (§15).
        if (IsPlaceObstructedByPlayers(player, edit.X, edit.Y, edit.Z, online))
            return RejectPlace(player, edit);

        if (!World.WorldColumn.InRange(edit.Y))
        {
            player.World.Logger?.Debug(
                $"Place refused (outside the world's height) for {player.Username} @ {edit.X},{edit.Y},{edit.Z}");
            return RejectPlace(player, edit);
        }

        // Plan the whole edit (the clicked cell plus whatever a coupled block takes along) without touching anything, and let the
        // policies judge it before an item is consumed or a cell is written.
        var placedId = edit.BlockRuntimeId;
        _extra.Clear();
        BlockShapes.OnPlaced(_world, edit.X, edit.Y, edit.Z, placedId, _extra);
        _extra.RemoveAll(write => !World.WorldColumn.InRange(write.Y));
        var decision = Evaluate(player, BlockEditKind.Place, edit, existing);
        if (!decision.IsAllowed)
            return DenyPlace(player, edit, decision);

        var consumedPlacementStack = false;
        InventorySnapshot placementSnapshot = default;
        if (player.GameMode != GameMode.Creative)
        {
            var slot = edit.HotbarSlot;
            if (!PlayerInventory.IsValidHotbarSlot(slot) ||
                (edit.HasExpectedPlacementStackId &&
                 player.Inventory.Get(slot).Id != edit.ExpectedPlacementStackId))
                return RejectPlace(player, edit);

            placementSnapshot = player.Inventory.CaptureSnapshot();
            if (!player.Inventory.TryConsumeOne(slot))
                return RejectPlace(player, edit);
            consumedPlacementStack = true;
        }

        if (!_world.TrySetBlock(edit.X, edit.Y, edit.Z, placedId))
        {
            if (consumedPlacementStack)
                player.Inventory.RestoreSnapshot(placementSnapshot);

            _extra.Clear();
            return RejectPlace(player, edit);
        }

        _appliedId = placedId;
        CommitExtraWrites();

        // A placed container gets its block entity now (ADR §188); a chest also tells the clients its tile (and its new partner's).
        if (BlockContainers.TryResolve(_world, edit.X, edit.Y, edit.Z, out var placedContainer) && placedContainer.SlotCount > 0)
        {
            placedContainer.Prepare(_world);
            _world.MarkBlockEntityDirty(edit.X, edit.Z);
            if (placedContainer.Kind == ContainerKind.Chest)
                ChestActorFanout.PublishWithPartner(online, _world, edit.X, edit.Y, edit.Z);
        }
        else if (CampfireType.IsCampfire(placedId))
        {
            _ = _world.Campfires.Ensure(edit.X, edit.Y, edit.Z);
            _world.MarkBlockEntityDirty(edit.X, edit.Z);
        }

        BlockSoundFanout.Place(online, player.Client, edit.X, edit.Y, edit.Z, edit.BlockRuntimeId);

        if (consumedPlacementStack)
        {
            player.Client.Inventory.SendInventoryContent(player.Inventory);
            _world.Persistence.PersistInventory(player);
        }

        PublishApplied(player, BlockEditKind.Place);
        return true;
    }

    private bool TryBreak(global::Zenith.Player.Player player, in BlockEditIntent edit, GameClock clock, IReadOnlyList<global::Zenith.Player.Player> online)
    {
        var previous = _world.GetBlock(edit.X, edit.Y, edit.Z);
        if (previous == World.World.AirRuntimeId)
            return RejectBreak(player, online, edit);

        var creative = player.GameMode == GameMode.Creative;
        if (!creative && !IsBreakAuthorized(player, edit, previous, clock))
            return RejectBreak(player, online, edit);

        // The container is resolved while the broken cell is still its block (a chest's pair still stands, §56 / §36).
        var container = BlockContainers.TryResolveBroken(_world, edit.X, edit.Y, edit.Z, previous, out var resolved) ? resolved : null;
        // A campfire has no window but holds food, which falls out like a container's contents (ADR §188).
        var contents = container is { SlotCount: > 0 } ? container.BrokenContents() : Campfires.BrokenContents(_world, edit.X, edit.Y, edit.Z, previous);

        // Plan the whole edit (a door takes its other half along) without touching anything, and let the policies judge it.
        _extra.Clear();
        BlockShapes.OnRemoved(_world, edit.X, edit.Y, edit.Z, previous, _extra);
        _extra.RemoveAll(write => !World.WorldColumn.InRange(write.Y));
        var decision = Evaluate(player, BlockEditKind.Break, edit, previous);
        if (!decision.IsAllowed)
            return DenyBreak(player, online, edit, decision);

        var shouldDrop = !creative && _world.Level.Rules.DoTileDrops && ShouldDropBrokenBlock(previous, player);
        if (!TryPlanDrops(player, edit, previous, contents, shouldDrop, out var floorDropRequests))
            return RejectBreak(player, online, edit);

        if (!_world.TrySetBlock(edit.X, edit.Y, edit.Z, edit.BlockRuntimeId))
            return RejectBreak(player, online, edit, "Break refused (outside the world's height)");

        _appliedId = World.World.AirRuntimeId;
        CommitExtraWrites();

        // Phase XXV — mining exhaustion source (survival only, matching HungerSystem's own
        // Creative skip). Small per-block value: mining alone barely dents hunger in vanilla
        // either, sprinting dominates.
        if (!creative)
        {
            player.Exhaustion += HungerSystem.MiningExhaustionPerBlock;
            WearHeldTool(player);
        }

        // Stop crack at the broken cell — dig target may already be cleared after queue (§27).
        BlockCrackFanout.Stop(online, player.Client, edit.X, edit.Y, edit.Z);
        BlockSoundFanout.Break(online, player.Client, edit.X, edit.Y, edit.Z, previous);
        if (player.Dig.IsBreakTarget(edit.X, edit.Y, edit.Z))
            player.Dig.AbortBreak();

        var containerExperience = 0;
        if (container is not null)
        {
            // Every viewer's window closes, whatever the container (ADR §188): a window left open on a block that no longer exists
            // would have the server refuse everything its client does next, and a crafting table's grid would keep crafting 3x3.
            ContainerWindows.CloseAllCovering(edit.X, edit.Y, edit.Z, online);
            containerExperience = container.ReleaseExperience(null, _random);
            container.Remove(_world, online, player.Client);
        }
        else if (contents is not null)
        {
            Campfires.Remove(_world, edit.X, edit.Y, edit.Z);
        }

        if (floorDropRequests is { Count: > 0 })
        {
            if (!FloorDropFanout.TryDepositBatch(
                    _world, _players, online, edit.X, edit.Y, edit.Z, floorDropRequests,
                    velocityX: BlockSpill.PopSideways(_random), velocityY: BlockSpill.PopUp, velocityZ: BlockSpill.PopSideways(_random)))
                throw new InvalidOperationException("Prevalidated block-drop floor commit failed.");

            player.World.Logger?.Debug($"Break → floor drop for {player.Username} @ {edit.X},{edit.Y},{edit.Z}");
        }

        if (shouldDrop && BlockExperience.TryRoll(previous, _random, out var points))
            Zenith.Gameplay.Entities.MobKillReward.Grant(player, points, online, _world, _players, _random, edit.X + .5f, edit.Y + .5f, edit.Z + .5f);
        // A broken furnace lets out the experience it stored, whoever breaks it and however (ADR §188).
        if (containerExperience > 0)
            Zenith.Gameplay.Entities.MobKillReward.Grant(player, containerExperience, online, _world, _players, _random, edit.X + .5f, edit.Y + .5f, edit.Z + .5f);

        PublishApplied(player, BlockEditKind.Break);
        return true;
    }

    /// <summary>Asks the policies about the edit just planned: the clicked cell first, then every cell it drags along.</summary>
    private PolicyDecision Evaluate(global::Zenith.Player.Player player, BlockEditKind kind, in BlockEditIntent edit, int before)
    {
        var cells = _cells;
        cells.Clear();
        cells.Add(new BlockCellChange(edit.X, edit.Y, edit.Z, before, edit.BlockRuntimeId));
        foreach (var write in _extra)
            cells.Add(new BlockCellChange(write.X, write.Y, write.Z, _world.GetBlock(write.X, write.Y, write.Z), write.BlockRuntimeId));
        return _policies.Evaluate(new BlockEditProposal(player.Principal, kind, _tick, CollectionsMarshal.AsSpan(cells)));
    }

    /// <summary>Asks the policies about a use-in-place edit: every cell the interaction would change, none of them "clicked".</summary>
    private PolicyDecision EvaluateInteraction(global::Zenith.Player.Player player)
    {
        var cells = _cells;
        cells.Clear();
        foreach (var write in _extra)
            cells.Add(new BlockCellChange(write.X, write.Y, write.Z, _world.GetBlock(write.X, write.Y, write.Z), write.BlockRuntimeId));
        return _policies.Evaluate(new BlockEditProposal(player.Principal, BlockEditKind.Interact, _tick, CollectionsMarshal.AsSpan(cells)));
    }

    /// <summary>A vetoed placement: nothing was consumed or written; the placer's client gets every cell it predicted put back.</summary>
    private bool DenyPlace(global::Zenith.Player.Player player, in BlockEditIntent edit, PolicyDecision decision)
    {
        player.World.Logger?.Debug($"Place denied for {player.Username} @ {edit.X},{edit.Y},{edit.Z}: {decision.Reason}");
        foreach (var cell in _cells) ResyncCellToBreaker(player, cell.X, cell.Y, cell.Z);
        _extra.Clear();
        return false;
    }

    private bool DenyBreak(
        global::Zenith.Player.Player player, IReadOnlyList<global::Zenith.Player.Player> online, in BlockEditIntent edit, PolicyDecision decision)
    {
        foreach (var cell in _cells) ResyncCellToBreaker(player, cell.X, cell.Y, cell.Z);
        _extra.Clear();
        return RejectBreak(player, online, edit, $"Break denied ({decision.Reason})");
    }

    /// <summary>The one fact of an applied edit, after every effect of it is done.</summary>
    private void PublishApplied(global::Zenith.Player.Player player, BlockEditKind kind)
    {
        if (_events is null) return;
        _events.Publish(new BlocksChanged(
            ++_nextOperation, player.Uuid, player.RuntimeId, kind, _tick, [.. _cells]));
    }

    /// <summary>
    /// Survival digging gate. A block with no dig profile (need &lt; 0, ADR §55) cannot be broken, and one that takes time needs the
    /// dig authorization the dig system prepared and the elapsed ticks it recorded.
    /// </summary>
    private bool IsBreakAuthorized(global::Zenith.Player.Player player, in BlockEditIntent edit, int previous, GameClock clock)
    {
        var held = player.Inventory.Get(player.SelectedHotbarSlot);
        var heldId = held.IsEmpty ? default : held.Id;
        var current = DigPenalty.BreakTicksFor(player, previous, heldId);
        // The dig was timed when it began; if the breaker has since landed or surfaced the client digs faster, so the faster of the two counts.
        // A break predicted in the same packet as its dig start carries no break time yet: the current one counts.
        var need = !edit.DigAuthorized || edit.DigRequiredTicks == DigIntent.RequiredTicksPending
            ? current
            : edit.DigRequiredTicks > 0 && current >= 0 ? Math.Min(edit.DigRequiredTicks, current) : edit.DigRequiredTicks;
        if (need < 0 || (need > 0 && !edit.DigAuthorized))
        {
            player.World.Logger?.Debug($"Break rejected (no dig auth) for {player.Username} @ {edit.X},{edit.Y},{edit.Z}");
            return false;
        }

        if (need == 0) return true;

        var elapsed = clock.CurrentTick >= edit.DigStartedTick
            ? clock.CurrentTick - edit.DigStartedTick
            : 0;
        // Inclusive last mining tick: client often sends predict_destroy when progress
        // completes on tick (need-1) relative to DigStartedTick (AuthInput start).
        // Requiring elapsed >= need made crack UI finish while the gate still rejected.
        var minElapsed = need > 1 ? (ulong)(need - 1) : (ulong)need;
        if (elapsed >= minElapsed) return true;

        player.World.Logger?.Debug(
            $"Break rejected (early) for {player.Username}: {elapsed}/{need} ticks (min={minElapsed})");
        return false;
    }

    /// <summary>
    /// What the break would put on the floor, and whether the floor can take it. A bounded floor store is part of the authoritative
    /// destination for a concrete block drop, so the break is refused before the source is removed when it cannot; accepted breaks
    /// publish ground loot before the ordinary pickup lifecycle. A chest's contents are always part of the plan.
    /// </summary>
    private bool TryPlanDrops(
        global::Zenith.Player.Player player,
        in BlockEditIntent edit,
        int previous,
        IReadOnlyList<InventorySlot>? contents,
        bool shouldDrop,
        out List<FloorDropFanout.DepositRequest>? requests)
    {
        requests = null;
        if (contents is not null)
        {
            // What the container held always falls out; the block itself only when it would drop.
            requests = [];
            foreach (var stack in contents)
            {
                if (stack.IsEmpty) continue;
                var id = stack.Id.IsBlock ? StackId.FromBlock(stack.Id.Value) : stack.Id;
                requests.Add(new FloorDropFanout.DepositRequest(id, stack.Count));
            }

            if (shouldDrop)
            {
                _rolled.Clear();
                BlockLoot.Roll(previous, _random, _rolled, LootTool.Of(player.Inventory.Get(player.SelectedHotbarSlot).Id));
                foreach (var drop in _rolled)
                    requests.Add(new FloorDropFanout.DepositRequest(drop.Id, drop.Count));
            }

            if (requests.Count > 0 && !FloorDropFanout.CanDepositBatch(_world, edit.X, edit.Y, edit.Z, requests))
            {
                player.World.Logger?.Debug(
                    $"Break refused (no loot destination for what the block held) for {player.Username} @ {edit.X},{edit.Y},{edit.Z}");
                return false;
            }

            return true;
        }

        if (!shouldDrop) return true;

        _rolled.Clear();
        BlockLoot.Roll(previous, _random, _rolled, LootTool.Of(player.Inventory.Get(player.SelectedHotbarSlot).Id));
        if (_rolled.Count == 0) return true;

        requests = [.. _rolled.Select(drop => new FloorDropFanout.DepositRequest(drop.Id, drop.Count))];
        if (FloorDropFanout.CanDepositBatch(_world, edit.X, edit.Y, edit.Z, requests)) return true;

        player.World.Logger?.Debug(
            $"Break refused (no loot destination) for {player.Username} @ {edit.X},{edit.Y},{edit.Z}");
        return false;
    }

    /// <summary>Applies the shape writes a placement/removal produced (the other half of a door); drops those a world refuses.</summary>
    private void CommitExtraWrites(SetBlockFlags flags = SetBlockFlags.Default)
    {
        for (var i = _extra.Count - 1; i >= 0; i--)
        {
            var write = _extra[i];
            if (!_world.TrySetBlock(write.X, write.Y, write.Z, write.BlockRuntimeId, flags))
                _extra.RemoveAt(i);
        }
    }

    /// <summary>Right-click open/close for doors, trapdoors and fence gates.</summary>
    private bool ApplyToggle(global::Zenith.Player.Player player, in BlockEditIntent edit)
    {
        if (!edit.IsInWorldBounds() || !IsWithinReach(player, edit.X, edit.Y, edit.Z)) return false;
        if (!BlockShapes.TryInteract(_world, edit.X, edit.Y, edit.Z, _extra)) return false;
        // The interaction is planned (nothing written yet), so the policies judge every cell it would flip before any of them does.
        var decision = EvaluateInteraction(player);
        if (!decision.IsAllowed)
        {
            player.World.Logger?.Debug($"Interact denied for {player.Username} @ {edit.X},{edit.Y},{edit.Z}: {decision.Reason}");
            foreach (var cell in _cells) ResyncCellToBreaker(player, cell.X, cell.Y, cell.Z);
            _extra.Clear();
            return false;
        }

        // Opening or closing changes nothing a neighbour depends on.
        CommitExtraWrites(SetBlockFlags.None);
        if (_extra.Count == 0) return false;
        // A write the world refused was dropped from _extra; the fact names only what really changed.
        _cells.RemoveAll(cell => !_extra.Exists(write => write.X == cell.X && write.Y == cell.Y && write.Z == cell.Z));
        PublishApplied(player, BlockEditKind.Interact);
        return true;
    }

    /// <summary>Hoe right-click on dirt or grass: requires open space above, checks BlockEditPolicies as Interact, wears hoe by 1 in Survival.</summary>
    private bool ApplyTill(global::Zenith.Player.Player player, in BlockEditIntent edit, IReadOnlyList<global::Zenith.Player.Player> online)
    {
        if (!edit.IsInWorldBounds() || !IsWithinReach(player, edit.X, edit.Y, edit.Z))
        {
            ResyncCellToBreaker(player, edit.X, edit.Y, edit.Z);
            return false;
        }

        var before = _world.GetBlock(edit.X, edit.Y, edit.Z);
        if ((before != Blocks.Dirt && before != Blocks.GrassBlock) ||
            (edit.Y < World.WorldColumn.MaxY && !Blocks.IsAir(_world.GetBlock(edit.X, edit.Y + 1, edit.Z))))
        {
            ResyncCellToBreaker(player, edit.X, edit.Y, edit.Z);
            return false;
        }

        var slot = edit.HotbarSlot;
        if (!PlayerInventory.IsValidHotbarSlot(slot))
        {
            ResyncCellToBreaker(player, edit.X, edit.Y, edit.Z);
            return false;
        }

        var held = player.Inventory.Get(slot);
        if (held.IsEmpty || !Tools.IsHoe(held.Id) || (edit.HasExpectedPlacementStackId && held.Id != edit.ExpectedPlacementStackId))
        {
            ResyncCellToBreaker(player, edit.X, edit.Y, edit.Z);
            return false;
        }

        var after = Blocks.Farmland;
        _cells.Clear();
        _cells.Add(new BlockCellChange(edit.X, edit.Y, edit.Z, before, after));
        var decision = _policies.Evaluate(new BlockEditProposal(player.Principal, BlockEditKind.Interact, _tick, CollectionsMarshal.AsSpan(_cells)));
        if (!decision.IsAllowed)
        {
            player.World.Logger?.Debug($"Till denied for {player.Username} @ {edit.X},{edit.Y},{edit.Z}: {decision.Reason}");
            ResyncCellToBreaker(player, edit.X, edit.Y, edit.Z);
            return false;
        }

        if (!_world.TrySetBlock(edit.X, edit.Y, edit.Z, after))
        {
            ResyncCellToBreaker(player, edit.X, edit.Y, edit.Z);
            return false;
        }

        _appliedId = after;
        if (player.GameMode != GameMode.Creative)
            WearToolSlot(player, slot);

        BlockSoundFanout.Place(online, player.Client, edit.X, edit.Y, edit.Z, after);
        PublishApplied(player, BlockEditKind.Interact);
        return true;
    }

    /// <summary>
    /// A right click on a campfire (ADR §188): food goes on the first free place to cook (one item, taken from the hand in survival); a
    /// shovel puts a lit campfire out and wears by one. Both are judged as an interaction with the campfire's cell.
    /// </summary>
    private bool ApplyCampfireUse(global::Zenith.Player.Player player, in BlockEditIntent edit, IReadOnlyList<global::Zenith.Player.Player> online)
    {
        if (!edit.IsInWorldBounds() || !IsWithinReach(player, edit.X, edit.Y, edit.Z) || !PlayerInventory.IsValidHotbarSlot(edit.HotbarSlot))
            return false;
        var before = _world.GetBlock(edit.X, edit.Y, edit.Z);
        var held = player.Inventory.Get(edit.HotbarSlot);
        if (held.IsEmpty || (edit.HasExpectedPlacementStackId && held.Id != edit.ExpectedPlacementStackId))
        {
            ResyncCellToBreaker(player, edit.X, edit.Y, edit.Z);
            return false;
        }

        var use = Campfires.UseOf(before, held.Id, FurnaceRecipes.Current);
        if (use == Campfires.Use.None) return false;
        var after = use == Campfires.Use.Extinguish ? CampfireType.WithExtinguished(before, true) : before;
        _cells.Clear();
        _cells.Add(new BlockCellChange(edit.X, edit.Y, edit.Z, before, after));
        var decision = _policies.Evaluate(new BlockEditProposal(player.Principal, BlockEditKind.Interact, _tick, CollectionsMarshal.AsSpan(_cells)));
        if (!decision.IsAllowed)
        {
            player.World.Logger?.Debug($"Campfire use denied for {player.Username} @ {edit.X},{edit.Y},{edit.Z}: {decision.Reason}");
            ResyncCellToBreaker(player, edit.X, edit.Y, edit.Z);
            player.Client.Inventory.SendInventoryContent(player.Inventory);
            return false;
        }

        if (use == Campfires.Use.Extinguish)
        {
            if (!_world.TrySetBlock(edit.X, edit.Y, edit.Z, after)) return false;
            _appliedId = after;
            if (player.GameMode != GameMode.Creative) WearToolSlot(player, edit.HotbarSlot);
            PublishApplied(player, BlockEditKind.Interact);
            return true;
        }

        var food = held.Id.IsBlock ? StackId.FromBlock(held.Id.Value) : held.Id;
        if (!Campfires.TryAddFood(_world, edit.X, edit.Y, edit.Z, food))
        {
            player.Client.Inventory.SendInventoryContent(player.Inventory);
            return false;
        }

        if (player.GameMode != GameMode.Creative)
        {
            _ = player.Inventory.TryConsumeOne(edit.HotbarSlot);
            _world.Persistence.PersistInventory(player);
        }
        player.Client.Inventory.SendInventoryContent(player.Inventory);
        CampfireActorFanout.Publish(online, _world, edit.X, edit.Y, edit.Z);
        _appliedId = before; // the block is unchanged; resending it settles any client prediction
        return true;
    }

    /// <summary>Landing on farmland after a fall reverts it to dirt (policed as Interact); BlockUpdateSystem then breaks any crop above.</summary>
    private bool ApplyTrample(global::Zenith.Player.Player player, in BlockEditIntent edit)
    {
        if (!edit.IsInWorldBounds()) return false;
        var before = _world.GetBlock(edit.X, edit.Y, edit.Z);
        if (!Blocks.IsFarmland(before)) return false;

        var after = Blocks.Dirt;
        _cells.Clear();
        _cells.Add(new BlockCellChange(edit.X, edit.Y, edit.Z, before, after));
        var decision = _policies.Evaluate(new BlockEditProposal(player.Principal, BlockEditKind.Interact, _tick, CollectionsMarshal.AsSpan(_cells)));
        if (!decision.IsAllowed)
        {
            player.World.Logger?.Debug($"Trample denied for {player.Username} @ {edit.X},{edit.Y},{edit.Z}: {decision.Reason}");
            ResyncCellToBreaker(player, edit.X, edit.Y, edit.Z);
            return false;
        }

        if (!_world.TrySetBlock(edit.X, edit.Y, edit.Z, after)) return false;
        _appliedId = after;
        PublishApplied(player, BlockEditKind.Interact);
        return true;
    }

    /// <summary>Self UpdateBlock with server truth — kills client ghost after reject (§27).</summary>
    private void ResyncCellToBreaker(global::Zenith.Player.Player player, int x, int y, int z)
    {
        if (!player.IsInGame) return;
        player.Client.World.SendUpdateBlock(x, y, z, _world.GetBlock(x, y, z));
    }

    /// <summary>
    /// DigAuthorized Predict clears the dig lock before tick (chain-break Continue). On reject the
    /// crack LevelEvent must still Stop — otherwise peers/miner keep cracking while Resync restores
    /// the block (§27 dig lifecycle).
    /// </summary>
    private void RejectBreakToBreaker(
        global::Zenith.Player.Player player,
        IReadOnlyList<global::Zenith.Player.Player> online,
        int x,
        int y,
        int z)
    {
        BlockCrackFanout.Stop(online, player.Client, x, y, z);
        if (player.Dig.IsBreakTarget(x, y, z))
            player.Dig.AbortBreak();
        ResyncCellToBreaker(player, x, y, z);
    }

    /// <summary>
    /// A durable held item (ADR §148) takes one point of wear per block it breaks, and is gone when it reaches its
    /// maximum. Approximation, not yet checked against BDS: vanilla charges swords 2 and spares blocks that break
    /// instantly; here every dig-profiled block costs 1 and non-tools never reach this (they are not durable).
    /// </summary>
    private void WearHeldTool(global::Zenith.Player.Player player) =>
        WearToolSlot(player, player.SelectedHotbarSlot);

    private void WearToolSlot(global::Zenith.Player.Player player, int slot)
    {
        if (!PlayerInventory.IsValidHotbarSlot(slot)) return;

        var outcome = ItemWear.Apply(_durability, player.Inventory.Get(slot), 1, out var after);
        if (outcome == ItemWear.Outcome.NotDurable) return;

        if (!player.Inventory.TrySet(slot, after.IsEmpty ? StackId.Empty : after.Id, after.IsEmpty ? 0 : after.Count))
            return;
        // The client predicts its own wear, but only the server's stack is authoritative: resend it, and persist.
        player.Client.Inventory.SendInventoryContent(player.Inventory);
        _world.Persistence.PersistInventory(player);
    }

    /// <summary>
    /// Survival block loot gate (ADR §74, §186): the held tool must be one that gets the block's loot in BDS. A wrong tool or an empty hand
    /// breaks the cell but drops nothing, and a block BDS never drops (glass, packed ice) drops nothing whatever the tool.
    /// </summary>
    private static bool ShouldDropBrokenBlock(int previousRuntimeId, global::Zenith.Player.Player player)
    {
        if (!Blocks.TryGetDigProfile(previousRuntimeId, out var profile) || profile.Harvest == Harvest.Any)
            return true;

        var held = player.Inventory.Get(player.SelectedHotbarSlot);
        // A silk-touch tool harvests a block whose definition says what silk touch gets (ADR §189).
        if (LootTool.Of(held.Id).SilkTouch > 0 && BlockLoot.HasSilkDrop(previousRuntimeId)) return true;
        var tool = held.Id.IsItem ? Tools.AsTool(held.Id.Value) : ToolInfo.None;
        return BreakDuration.IsHarvestable(profile, tool);
    }

    /// <summary>
    /// True when the place cell intersects the placer or another InGame player's standing BB
    /// (inset by <see cref="EntityHitboxes.PlaceCollisionEpsilon"/>). Floor drops are not scanned.
    /// </summary>
    internal static bool IsPlaceObstructedByPlayers(
        global::Zenith.Player.Player placer,
        int x,
        int y,
        int z,
        IReadOnlyList<global::Zenith.Player.Player> online)
    {
        var cell = EntityHitboxes.BlockCell(x, y, z);
        var placerBb = EntityHitboxes.StandingForPlaceCheck(
            placer.PositionX, placer.PositionY, placer.PositionZ);
        if (cell.Intersects(placerBb))
            return true;

        for (var i = 0; i < online.Count; i++)
        {
            var peer = online[i];
            if (!peer.IsInGame || ReferenceEquals(peer, placer))
                continue;

            var peerBb = EntityHitboxes.StandingForPlaceCheck(
                peer.PositionX, peer.PositionY, peer.PositionZ);
            if (cell.Intersects(peerBb))
                return true;
        }

        return false;
    }

    internal static bool IsWithinReach(global::Zenith.Player.Player player, int x, int y, int z)
    {
        var eyeX = player.PositionX;
        var eyeY = player.PositionY + Blocks.PlayerEyeHeight;
        var eyeZ = player.PositionZ;
        var dx = eyeX - (x + 0.5f);
        var dy = eyeY - (y + 0.5f);
        var dz = eyeZ - (z + 0.5f);
        var max = Player.Player.MaxBlockReach;
        return dx * dx + dy * dy + dz * dz <= max * max;
    }
}
