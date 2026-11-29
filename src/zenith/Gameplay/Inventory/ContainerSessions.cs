using Zenith.Gameplay.Policy;
using Zenith.Gameplay.Ports;
using System.Collections.Generic;
using Zenith.Gameplay.Runtime;
using Zenith.Player;
using Zenith.World;
using Zenith.Gameplay.Replication;
using Zenith.Gameplay.Survival;
using Zenith.Gameplay.WorldInteraction;

namespace Zenith.Gameplay.Inventory;

/// <summary>Opening and closing the container a player is looking at (inventory, chest, crafting table) and telling the client.</summary>
sealed class ContainerSessions
{
    private readonly World.World _world;

    private readonly ContainerAccessGuard _access;

    public ContainerSessions(World.World world, ContainerAccessGuard access)
    {
        _world = world;
        _access = access;
    }

    /// <summary>
    /// Keeps a window that is already open honest: when the player may no longer use the container they have open, the window is closed
    /// (lid and opener released, client told) and false is returned so the caller refuses whatever they were doing in it.
    /// </summary>
    public bool EnforceAccess(global::Zenith.Player.Player player, IReadOnlyList<global::Zenith.Player.Player> online)
    {
        if (player.Windows.OpenChest is { } view && !_access.Check(player, view, ContainerAccessKind.Transfer).IsAllowed)
        {
            if (player.Windows.OpenContainer is not { } active) return true;
            ChestLidFanout.ReleaseOpener(online, _world, player);
            player.Client.Inventory.EndOpenContainerSession();
            player.Client.Inventory.SendContainerClose(active.WindowId, active.WindowType);
            player.Level.Logger?.Debug($"Container access withdrawn for {player.Username}; window closed.");
            return false;
        }

        if (player.Windows.OpenBrewingStand is { } bs && !_access.Check(player, bs.X, bs.Y, bs.Z, ContainerAccessKind.Transfer).IsAllowed)
        {
            if (player.Windows.OpenContainer is not { } active) return true;
            ReleaseBrewingStandOpener(player);
            _ = player.Windows.TryClearOpenContainer(out _);
            player.Client.Inventory.EndOpenContainerSession();
            player.Client.Inventory.SendContainerClose(active.WindowId, active.WindowType);
            player.Level.Logger?.Debug($"Brewing stand access withdrawn for {player.Username}; window closed.");
            return false;
        }

        return true;
    }

    public void ReleaseBrewingStandOpener(global::Zenith.Player.Player player)
    {
        if (player.Windows.OpenBrewingStand is { } bs &&
            _world.BrewingStands.TryGet(bs.X, bs.Y, bs.Z, out var stand))
            stand.Openers.Remove(player.RuntimeId);
    }

    public void Apply(
        global::Zenith.Player.Player player,
        in InventoryWindowIntent intent,
        IReadOnlyList<global::Zenith.Player.Player> online)
    {
        var inv = player.Client.Inventory;
        switch (intent.Action)
        {
            case InventoryWindowIntent.Kind.OpenInventory:
                // Bedrock may retransmit Interact(OpenInventory) while awaiting the first
                // ContainerOpen. Re-emitting ContainerOpen for an already-open player view can
                // crash the client (Dragonfly's handler_interact documents this behavior).
                // The open-container state is gameplay-owned, so coalesce it here rather than
                // making the network handler a second writer.
                var inventoryAlreadyOpen = player.Windows.InventoryWindowOpen;
                if (inventoryAlreadyOpen && player.Windows.OpenContainer?.Generation == intent.Generation)
                    return;

                if (player.Windows.OpenChest.HasValue)
                    ChestLidFanout.ReleaseOpener(online, _world, player);
                if (player.Windows.OpenBrewingStand.HasValue)
                    ReleaseBrewingStandOpener(player);
                var inventorySession = player.Windows.OpenPlayerContainer(
                    (byte)InventoryContainerMap.WindowInventory,
                    InventoryContainerMap.WindowTypeInventory, intent.Generation);
                inv.BeginOpenContainerSession(inventorySession.Generation);
                if (!inventoryAlreadyOpen)
                    inv.SendContainerOpen(
                        (int)MathF.Floor(player.PositionX),
                        (int)MathF.Floor(player.PositionY),
                        (int)MathF.Floor(player.PositionZ));
                inv.SendUiInventoryContent(player);
                break;

            case InventoryWindowIntent.Kind.OpenChest:
                // Re-checked on the tick, as the brewing stand is: the cell must still be a chest within reach. Without this a client
                // could have the tick create chest storage on any cell, including one whose column is not resident (ADR §183).
                if (!Blocks.IsChest(_world.GetBlock(intent.X, intent.Y, intent.Z)) ||
                    !BlockEditSystem.IsWithinReach(player, intent.X, intent.Y, intent.Z))
                    return;

                var view = ChestPairing.ViewFor(_world, intent.X, intent.Y, intent.Z);
                // Judged before anything opens: no storage created, no opener registered, no lid, no contents sent.
                var access = _access.Check(player, view, ContainerAccessKind.Open);
                if (!access.IsAllowed)
                {
                    player.Level.Logger?.Debug($"Chest open denied for {player.Username} @ {intent.X},{intent.Y},{intent.Z}: {access.Reason}");
                    return;
                }

                // A chest block whose storage cell does not exist yet gets one here.
                _world.Chests.Ensure(view.PrimaryX, view.PrimaryY, view.PrimaryZ);
                var partnerX = 0;
                var partnerY = 0;
                var partnerZ = 0;
                if (view.TryGetPartner(out partnerX, out partnerY, out partnerZ))
                    _world.Chests.Ensure(partnerX, partnerY, partnerZ);

                if (player.Windows.OpenChest is { } previous &&
                    !previous.Contains(intent.X, intent.Y, intent.Z))
                    ChestLidFanout.ReleaseOpener(online, _world, player);
                if (player.Windows.OpenBrewingStand.HasValue)
                    ReleaseBrewingStandOpener(player);

                var chestSession = player.Windows.OpenChestContainer(
                    (byte)InventoryContainerMap.WindowChest,
                    InventoryContainerMap.WindowTypeChest,
                    view, intent.Generation);
                inv.BeginOpenContainerSession(chestSession.Generation);

                var primaryFirst = _world.Chests.TryAddOpener(
                    view.PrimaryX, view.PrimaryY, view.PrimaryZ, player.RuntimeId);
                var partnerFirst = false;
                if (view.TryGetPartner(out partnerX, out partnerY, out partnerZ))
                    partnerFirst = _world.Chests.TryAddOpener(partnerX, partnerY, partnerZ, player.RuntimeId);

                if (primaryFirst)
                    ChestLidFanout.Open(online, player.Client, view.PrimaryX, view.PrimaryY, view.PrimaryZ);
                if (partnerFirst)
                    ChestLidFanout.Open(online, player.Client, partnerX, partnerY, partnerZ);

                inv.SendChestOpen(intent.X, intent.Y, intent.Z);
                inv.SendChestContent(_world.Chests, view);
                inv.SendInventoryContent(player.Inventory);
                player.Level.Logger?.Debug(
                    $"Chest open for {player.Username} @ {intent.X},{intent.Y},{intent.Z} slots={view.SlotCount}");
                break;

            case InventoryWindowIntent.Kind.OpenCraftingTable:
                // The cell must still be a crafting table within reach (re-checked on the tick, ADR §183).
                if (!Blocks.IsCraftingTable(_world.GetBlock(intent.X, intent.Y, intent.Z)) ||
                    !BlockEditSystem.IsWithinReach(player, intent.X, intent.Y, intent.Z))
                    return;

                // Same re-transmit-crash risk OpenInventory's dedup guard above exists for.
                var tableAlreadyOpen = player.Windows.IsAtCraftingTable;
                if (tableAlreadyOpen && player.Windows.OpenContainer?.Generation == intent.Generation)
                    return;

                if (player.Windows.OpenChest.HasValue)
                    ChestLidFanout.ReleaseOpener(online, _world, player);
                if (player.Windows.OpenBrewingStand.HasValue)
                    ReleaseBrewingStandOpener(player);

                var tableSession = player.Windows.OpenCraftingTableContainer(
                    (byte)InventoryContainerMap.WindowCraftingTable,
                    InventoryContainerMap.WindowTypeWorkbench, intent.Generation);
                inv.BeginOpenContainerSession(tableSession.Generation);
                if (!tableAlreadyOpen)
                    inv.SendCraftingTableOpen(intent.X, intent.Y, intent.Z);
                inv.SendUiInventoryContent(player);
                break;

            case InventoryWindowIntent.Kind.OpenBrewingStand:
                if (!Blocks.IsBrewingStand(_world.GetBlock(intent.X, intent.Y, intent.Z)) ||
                    !BlockEditSystem.IsWithinReach(player, intent.X, intent.Y, intent.Z))
                    return;

                var brewAccess = _access.Check(player, intent.X, intent.Y, intent.Z, ContainerAccessKind.Open);
                if (!brewAccess.IsAllowed)
                {
                    player.Level.Logger?.Debug($"Brewing stand open denied for {player.Username} @ {intent.X},{intent.Y},{intent.Z}: {brewAccess.Reason}");
                    return;
                }

                if (player.Windows.OpenChest.HasValue)
                    ChestLidFanout.ReleaseOpener(online, _world, player);
                if (player.Windows.OpenBrewingStand is { } prevBs &&
                    (prevBs.X != intent.X || prevBs.Y != intent.Y || prevBs.Z != intent.Z))
                    ReleaseBrewingStandOpener(player);

                var stand = _world.BrewingStands.Ensure(intent.X, intent.Y, intent.Z);
                var brewSession = player.Windows.OpenBrewingStandContainer(
                    (byte)InventoryContainerMap.WindowBrewingStand,
                    InventoryContainerMap.WindowTypeBrewingStand,
                    intent.X, intent.Y, intent.Z, intent.Generation);
                inv.BeginOpenContainerSession(brewSession.Generation);
                stand.Openers.Add(player.RuntimeId);

                inv.SendBrewingStandOpen(intent.X, intent.Y, intent.Z);
                inv.SendBrewingStandContent(stand);
                inv.SendBrewingStandData(stand.BrewTime, stand.FuelAmount, stand.FuelTotal);
                inv.SendInventoryContent(player.Inventory);
                break;

            case InventoryWindowIntent.Kind.Close:
                // Phase XXIII-B fix: real Bedrock clients (documented in PocketMine's
                // InventoryManager::onClientRemoveWindow, "since 1.21.100 and probably earlier")
                // sometimes send WindowId 0xFF ("none", signed -1) instead of echoing the actual
                // window id — e.g. if another UI was already open when the close fired. Zenith's
                // exact-match check silently rejected that as "stale" and never cleared
                // player.Windows.OpenContainer, permanently locking the player out of every future
                // container open (found via real-client testing). Treat 0xFF as "close whatever is
                // currently open", the same workaround PocketMine uses.
                if (player.Windows.OpenContainer is not { } active)
                {
                    player.Level.Logger?.Debug(
                        $"Ignored stale container close from {player.Username}: {intent.WindowId}/{intent.WindowType}.");
                    return;
                }
                // Phase XXVI fix: WindowType ("ContainerType" on the wire) is NOT validated here —
                // confirmed against both PocketMine (onClientRemoveWindow only ever reasons about
                // windowId, the packet's ContainerType field is never even read) and Dragonfly
                // (ContainerCloseHandler switches purely on WindowID; ContainerType is only echoed
                // back in the ack, never compared). A real client was observed sending a stale/
                // unrelated ContainerType (247) on an otherwise-correct close (WindowId matched the
                // open chest exactly) — the previous WindowType comparison rejected that as
                // "mismatched", leaving the session open server-side and producing a rapid-fire
                // reopen loop client-side as it kept retrying. gophertunnel's own doc comment on this
                // field confirms it exists to validate a *server-initiated* close on the client side,
                // not something the server should validate on an incoming client-initiated close.
                if (active.Generation != intent.Generation ||
                    (intent.WindowId != InventoryWindowIntent.UnknownWindowId && active.WindowId != intent.WindowId))
                {
                    player.Level.Logger?.Debug(
                        $"Ignored mismatched container close from {player.Username}: {intent.WindowId}/{intent.WindowType} (active {active.WindowId}/{active.WindowType}).");
                    return;
                }

                if (active.Target == OpenContainerSession.TargetKind.Chest)
                    ChestLidFanout.ReleaseOpener(online, _world, player);
                else
                {
                    if (active.Target == OpenContainerSession.TargetKind.BrewingStand)
                        ReleaseBrewingStandOpener(player);
                    _ = player.Windows.TryCloseContainer(active.WindowId, active.WindowType, out _);
                }
                inv.EndOpenContainerSession();
                inv.SendContainerClose(active.WindowId, active.WindowType);
                break;
        }
    }
}
