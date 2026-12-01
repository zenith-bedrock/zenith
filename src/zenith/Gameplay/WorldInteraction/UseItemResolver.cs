using Zenith.Gameplay.Ports;
using Zenith.Gameplay.Inventory;
using Zenith.Gameplay.Replication;
using Zenith.Gameplay.Survival;
using Zenith.Gameplay.WorldInteraction.Fluids;
using Zenith.Player;
using Zenith.World;

namespace Zenith.Gameplay.WorldInteraction;

/// <summary>
/// Turns one use-item request into the intent of the system that owns it (block edit, bucket, item use, eating, container window),
/// on the game loop, against the authoritative block and held stack (ADR §183). The held-stack claim was already checked by
/// <see cref="HeldActionSystem"/>. On the loop a column that is not resident reads as the world's unknown edge, which nothing can be
/// placed into or opened (ADR §183).
/// </summary>
sealed class UseItemResolver(World.World world, ItemPalette palette, BucketItems buckets)
{
    public void Resolve(Player.Player player, int hotbarSlot, in UseItemRequest use, IReadOnlyList<Player.Player> online)
    {
        var log = player.World.Logger;
        switch (use.Action)
        {
            case UseItemAction.DestroyBlock:
                log?.Debug($"UseItem destroy from {player.Username} @ {use.X},{use.Y},{use.Z}");
                BreakRequests.TrySubmit(player, use.X, use.Y, use.Z);
                return;

            case UseItemAction.ClickAir:
                ResolveClickAir(player, hotbarSlot, online);
                return;

            case UseItemAction.AsAttack:
                // An attack-style use is a swing and nothing more (ADR §207). It used to launch an arrow whatever the player held, with
                // no bow and no ammunition. A projectile comes only from an item that throws one, through its own use (ClickAir).
                PlayerVisibility.RelaySwingArm(player, online, swing: ArmSwing.Attack);
                return;

            case UseItemAction.ClickBlock:
                ResolveClickBlock(player, hotbarSlot, use, online);
                return;
        }
    }

    private void ResolveClickAir(Player.Player player, int hotbarSlot, IReadOnlyList<Player.Player> online)
    {
        var held = player.Inventory.Get(hotbarSlot);
        if (held.Count > 0 && FoodItems.TryGet(palette, held.Id, out _))
        {
            if (!player.Intents.SubmitEatIntent(hotbarSlot, held))
                player.World.Logger?.Debug($"Dropped food start from {player.Username}: use queue full.");
            return;
        }

        if (held.Count > 0 && RangedWeapons.IsRangedWeapon(palette, held.Id))
        {
            // A bow starts drawing and a crossbow loading or shooting (ADR §401); the ranged-weapon step decides this tick.
            if (!player.Intents.SubmitRangedUse(RangedUseIntent.Start(hotbarSlot, held)))
                player.World.Logger?.Debug($"Dropped ranged use from {player.Username}: queue full.");
            return;
        }

        if (held.Count > 0 && ItemCapabilities.TryPlanThrow(palette, held.Id, out _))
        {
            if (!player.Intents.SubmitItemUse(ItemUseIntent.Air(hotbarSlot, held.Id)))
                player.World.Logger?.Debug($"Dropped throwable use from {player.Username}: queue full.");
            else
                PlayerVisibility.RelaySwingArm(player, online, swing: ArmSwing.Projectile);
            return;
        }

        // A click in the air is a peer animation only. A real entity hit carries its runtime id in ItemUseOnActor; turning an
        // untargeted swing into an attack would let system iteration pick an arbitrary nearby actor.
        PlayerVisibility.RelaySwingArm(player, online, swing: ArmSwing.Attack);
    }

    private void ResolveClickBlock(Player.Player player, int hotbarSlot, in UseItemRequest use, IReadOnlyList<Player.Player> online)
    {
        var log = player.World.Logger;
        var (blockX, blockY, blockZ, blockFace) = (use.X, use.Y, use.Z, use.Face);
        var stack = player.Inventory.Get(hotbarSlot);
        var clicked = world.GetBlock(blockX, blockY, blockZ);

        // A real client supplies the target block runtime id. Some compatible automation clients encode it as zero; zero is not a
        // Zenith block-state id, so it means "no client precondition". An explicit id that differs is a stale client view.
        if (use.ClickedBlockRuntimeId != 0 && clicked != use.ClickedBlockRuntimeId)
        {
            log?.Debug($"Rejected UseClickBlock from {player.Username}: client={use.ClickedBlockRuntimeId}, server={clicked} @ {blockX},{blockY},{blockZ}");
            player.Client.World.SendUpdateBlock(blockX, blockY, blockZ, clicked);
            return;
        }

        // A bucket works on water as much as on blocks, so it never falls through to block placement.
        if (buckets.IsBucket(stack.Id) || buckets.IsFlintAndSteel(stack.Id))
        {
            if (!player.Intents.SubmitBucket(new BucketIntent(blockX, blockY, blockZ, blockFace, hotbarSlot, stack.Id)))
                log?.Debug($"Dropped bucket use from {player.Username}: queue full.");
            else
                PlayerVisibility.RelaySwingArm(player, online, swing: ArmSwing.Build);
            return;
        }

        // Glass bottle fills from water before container/block placement checks.
        if (stack.Count > 0 && ItemCapabilities.TryPlanUseOnBlock(palette, stack.Id, world, blockX, blockY, blockZ, blockFace, out _))
        {
            if (!player.Intents.SubmitItemUse(ItemUseIntent.OnBlock(hotbarSlot, stack.Id, blockX, blockY, blockZ, blockFace)))
                log?.Debug($"Dropped item block-use from {player.Username}: queue full.");
            else
                PlayerVisibility.RelaySwingArm(player, online, swing: ArmSwing.Build);
            return;
        }

        // A minecart item on a rail puts a minecart there (ADR §405).
        if (stack.Count > 0 && ItemCapabilities.IsMinecart(palette, stack.Id) && RailShape.IsRail(clicked))
        {
            if (!player.Intents.SubmitItemUse(ItemUseIntent.OnBlock(hotbarSlot, stack.Id, blockX, blockY, blockZ, blockFace)))
                log?.Debug($"Dropped minecart use from {player.Username}: queue full.");
            else
                PlayerVisibility.RelaySwingArm(player, online, swing: ArmSwing.Build);
            return;
        }

        // A campfire takes food to cook and is put out by a shovel (ADR §188); neither is a block a player places.
        if (stack.Count > 0 && Campfires.UseOf(clicked, stack.Id, FurnaceRecipes.Current) != Campfires.Use.None)
        {
            var campfireUse = BlockEditIntent.CampfireUse(blockX, blockY, blockZ, hotbarSlot, stack.Id) with { SwingOnApply = ArmSwing.Build };
            if (!player.Intents.SubmitBlockEdit(campfireUse))
                log?.Debug($"Dropped campfire use from {player.Username}: block-edit queue full.");
            return;
        }

        // Chest / crafting table / brewing stand (§56 / ADR §139): empty hand or not sneaking opens; sneaking with a block places on
        // the face. Movement already applied this tick's input, so IsSneaking is the sneak bit of the packet that carried the use.
        var emptyHand = stack.IsEmpty || stack.Count <= 0;
        if (BlockContainers.IsContainer(clicked))
        {
            if (emptyHand || !player.IsSneaking)
            {
                var window = InventoryWindowIntent.OpenBlock(blockX, blockY, blockZ, BlockContainers.TargetOf(clicked));
                if (!player.Windows.SubmitWindowIntent(window))
                    log?.Debug($"Dropped container open from {player.Username}: window queue full.");
                return;
            }
        }

        // Doors, trapdoors and fence gates open and close on right click (sneaking with a block in hand places instead).
        if (BlockShapes.IsInteractive(clicked) && (emptyHand || !player.IsSneaking))
        {
            if (!player.Intents.SubmitBlockEdit(BlockEditIntent.Toggle(blockX, blockY, blockZ)))
                log?.Debug($"Dropped door toggle from {player.Username}: block-edit queue full.");
            return;
        }

        // A bow or crossbow used on a block is used as in the air (ADR §401): it places nothing.
        if (stack.Count > 0 && RangedWeapons.IsRangedWeapon(palette, stack.Id))
        {
            ResolveClickAir(player, hotbarSlot, online);
            return;
        }

        if (stack.Count > 0 && ItemCapabilities.TryPlanThrow(palette, stack.Id, out _))
        {
            if (!player.Intents.SubmitItemUse(ItemUseIntent.OnBlock(hotbarSlot, stack.Id, blockX, blockY, blockZ, blockFace)))
                log?.Debug($"Dropped throwable block-use from {player.Username}: queue full.");
            else
                PlayerVisibility.RelaySwingArm(player, online, swing: ArmSwing.Projectile);
            return;
        }

        if (!PlayerInventory.IsValidStackCount(stack.Count) || stack.Count <= 0)
        {
            log?.Debug($"Rejected place: invalid/empty stack count {stack.Count}");
            return;
        }

        // Hoe on dirt or grass (any face except the underside) tills it into farmland when air sits above.
        if (Tools.IsHoe(stack.Id) && (clicked == Blocks.Dirt || clicked == Blocks.GrassBlock) && blockFace != 0)
        {
            var till = BlockEditIntent.Till(blockX, blockY, blockZ, hotbarSlot, stack.Id);
            if (!till.IsInWorldBounds()) return;
            if (!player.Intents.SubmitBlockEdit(till))
                log?.Debug($"Dropped hoe till from {player.Username}: block-edit queue full.");
            else
                PlayerVisibility.RelaySwingArm(player, online, swing: ArmSwing.Build);
            return;
        }

        if (!TryGetPlacedRuntimeId(player, stack.Id, out var runtimeId)) return;
        if (!Blocks.IsPlaceable(runtimeId))
        {
            log?.Debug($"Rejected place: non-placeable runtime {runtimeId} from {player.Username}");
            return;
        }

        var (tx, ty, tz) = BlockFaces.Offset(blockX, blockY, blockZ, blockFace);
        var heldKind = Blocks.Catalog.KindOf(runtimeId);
        if (heldKind == BlockKind.Slab &&
            BlockShapes.TryMergeSlab(clicked, runtimeId, requireOppositeHalf: false, blockFace, out var mergedAtClick))
        {
            // Second slab onto the open half of the slab that was clicked: the clicked cell becomes a double slab.
            SubmitPlacement(player, blockX, blockY, blockZ, mergedAtClick, hotbarSlot, stack.Id, online);
            return;
        }

        var atTarget = world.GetBlock(tx, ty, tz);

        if (!Blocks.IsChest(runtimeId))
        {
            // The block's shape picks the state the placement implies (stairs, slabs, doors…) and refuses a spot where it could not
            // stand (a flower without ground, a torch without a wall) so nothing floats.
            if (!BlockShapes.TryResolve(runtimeId, blockFace, use.ClickY, player.Yaw, out runtimeId) ||
                !BlockShapes.CanExist(world, tx, ty, tz, runtimeId))
            {
                log?.Debug($"Rejected place: no valid state/support at {tx},{ty},{tz} for {player.Username}");
                player.Client.World.SendUpdateBlock(tx, ty, tz, atTarget);
                return;
            }
        }
        else
        {
            runtimeId = ChestPairing.AlignFacingWithNeighbor(world, tx, ty, tz, runtimeId);
        }

        if (heldKind == BlockKind.Slab &&
            BlockShapes.TryMergeSlab(atTarget, runtimeId, requireOppositeHalf: true, null, out var mergedAtTarget))
            runtimeId = mergedAtTarget;

        SubmitPlacement(player, tx, ty, tz, runtimeId, hotbarSlot, stack.Id, online);
    }

    /// <summary>The block a held stack places: a block stack is its own state; seeds, brewing stands and doors are items with a block form.</summary>
    private bool TryGetPlacedRuntimeId(Player.Player player, StackId held, out int runtimeId)
    {
        runtimeId = World.World.AirRuntimeId;
        if (held.IsBlock)
            runtimeId = held.Value;
        else if (held.IsItem && palette.TryGetName(held.Value, out var heldItemName))
        {
            if (heldItemName == ItemNames.WheatSeeds)
                runtimeId = Blocks.Wheat;
            else if (heldItemName == ItemNames.BrewingStand)
                runtimeId = Blocks.BrewingStand;
            else if (heldItemName == ItemNames.Redstone && Blocks.TryGetDefaultRuntimeId(ItemNames.RedstoneWire, out var wire))
                runtimeId = wire; // redstone dust is placed from the redstone item (ADR §407)
            else if (Blocks.TryGetDefaultRuntimeId(heldItemName, out var blockOfItem) &&
                     (Blocks.Catalog.KindOf(blockOfItem) is BlockKind.Door or BlockKind.Rail or BlockKind.Attached or BlockKind.Torch ||
                      CampfireType.IsCampfire(blockOfItem)))
                runtimeId = blockOfItem; // doors, campfires, rails, levers, buttons and torches may be items in the catalogue; their block form is placed
            else
                return false;
        }
        else
            return false;

        if (runtimeId == World.World.AirRuntimeId) return false;
        // Facing policy on live place only: BlockEditSystem keeps a raw chest id as given.
        if (Blocks.IsChest(runtimeId))
            runtimeId = ChestFacing.RuntimeIdFromYaw(player.Yaw);
        return true;
    }

    private static void SubmitPlacement(
        Player.Player player, int x, int y, int z, int runtimeId, int hotbarSlot, StackId held, IReadOnlyList<Player.Player> online)
    {
        var intent = BlockEditIntent.Set(x, y, z, runtimeId, hotbarSlot, held);
        if (!intent.IsInWorldBounds())
        {
            player.World.Logger?.Debug($"Rejected place OOB from {player.Username}");
            return;
        }

        if (!player.Intents.SubmitBlockEdit(intent))
        {
            player.World.Logger?.Debug($"Dropped place from {player.Username} @ {x},{y},{z}: block-edit queue full.");
            return;
        }

        PlayerVisibility.RelaySwingArm(player, online, swing: ArmSwing.Build);
        player.World.Logger?.Debug($"Place queued from {player.Username} @ {x},{y},{z} rid={runtimeId}");
    }
}
