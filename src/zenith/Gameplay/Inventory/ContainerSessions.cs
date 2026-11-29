using Zenith.Gameplay.Policy;
using Zenith.Player;

namespace Zenith.Gameplay.Inventory;

/// <summary>
/// Opening and closing the window a player is looking at (their inventory, or any block container) and telling the client. One open
/// path and one close path for every container (ADR §188).
/// </summary>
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
    /// (viewer released, client told) and false is returned so the caller refuses whatever they were doing in it.
    /// </summary>
    public bool EnforceAccess(global::Zenith.Player.Player player, IReadOnlyList<global::Zenith.Player.Player> online)
    {
        if (player.Windows.OpenBlockContainer is not { } container ||
            container.CheckAccess(_access, player, ContainerAccessKind.Transfer).IsAllowed)
            return true;

        ContainerWindows.Close(player, online, tellClient: true);
        player.World.Logger?.Debug($"Container access withdrawn for {player.Username}; window closed.");
        return false;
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

                player.Windows.OpenBlockContainer?.RemoveViewer(player, online);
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

            case InventoryWindowIntent.Kind.OpenBlock:
                OpenBlock(player, intent, online);
                break;

            case InventoryWindowIntent.Kind.Close:
                // Phase XXIII-B fix: real Bedrock clients (documented in PocketMine's
                // InventoryManager::onClientRemoveWindow, "since 1.21.100 and probably earlier")
                // sometimes send WindowId 0xFF ("none", signed -1) instead of echoing the actual
                // window id — e.g. if another UI was already open when the close fired. Treat 0xFF
                // as "close whatever is currently open", the same workaround PocketMine uses.
                if (player.Windows.OpenContainer is not { } active)
                {
                    player.World.Logger?.Debug(
                        $"Ignored stale container close from {player.Username}: {intent.WindowId}/{intent.WindowType}.");
                    return;
                }
                // Phase XXVI fix: WindowType ("ContainerType" on the wire) is NOT validated here —
                // confirmed against both PocketMine (onClientRemoveWindow only ever reasons about
                // windowId) and Dragonfly (ContainerCloseHandler switches purely on WindowID). A real
                // client was observed sending a stale/unrelated ContainerType (247) on an otherwise-
                // correct close.
                if (active.Generation != intent.Generation ||
                    (intent.WindowId != InventoryWindowIntent.UnknownWindowId && active.WindowId != intent.WindowId))
                {
                    player.World.Logger?.Debug(
                        $"Ignored mismatched container close from {player.Username}: {intent.WindowId}/{intent.WindowType} (active {active.WindowId}/{active.WindowType}).");
                    return;
                }

                ContainerWindows.Close(player, online, tellClient: true);
                break;
        }
    }

    /// <summary>
    /// The cell must still be the container that was clicked, within reach, and open to this player (re-checked on the tick, ADR §183).
    /// Without the check a client could have the tick create storage on any cell.
    /// </summary>
    private void OpenBlock(global::Zenith.Player.Player player, in InventoryWindowIntent intent, IReadOnlyList<global::Zenith.Player.Player> online)
    {
        if (!BlockContainers.TryResolve(_world, intent.X, intent.Y, intent.Z, out var container) ||
            OpenContainerSession.TargetOf(container) != intent.Target ||
            !container.InReach(player))
            return;

        var previous = player.Windows.OpenContainer;
        // Same re-transmit-crash risk the inventory guard above exists for: a crafting table already open in this generation stays as it is.
        if (previous is { Target: OpenContainerSession.TargetKind.CraftingTable } open && open.Generation == intent.Generation &&
            intent.Target == OpenContainerSession.TargetKind.CraftingTable)
            return;

        // Judged before anything opens: no storage created, no viewer registered, no lid, no contents sent.
        var access = container.CheckAccess(_access, player, ContainerAccessKind.Open);
        if (!access.IsAllowed)
        {
            player.World.Logger?.Debug($"{container.Kind} open denied for {player.Username} @ {intent.X},{intent.Y},{intent.Z}: {access.Reason}");
            return;
        }

        container.Prepare(_world);
        var reopen = previous?.Container is { } before && before.Kind == container.Kind && before.Cell == container.Cell;
        if (previous?.Container is { } old && !old.SharesStorageWith(container))
            old.RemoveViewer(player, online);

        var session = player.Windows.OpenBlock(container, intent.WindowId, intent.Generation);
        var inv = player.Client.Inventory;
        inv.BeginOpenContainerSession(session.Generation);
        container.AddViewer(player, online);
        // A crafting table re-opened while open must not get a second ContainerOpen (it can crash the client).
        if (!(reopen && container.Kind == ContainerKind.CraftingTable))
            container.SendOpen(inv, session.WindowId);
        container.SendContent(inv, session.WindowId);
        inv.SendInventoryContent(player.Inventory);
        inv.SendUiInventoryContent(player);
        player.World.Logger?.Debug($"{container.Kind} open for {player.Username} @ {intent.X},{intent.Y},{intent.Z} window={session.WindowId}");
    }
}
