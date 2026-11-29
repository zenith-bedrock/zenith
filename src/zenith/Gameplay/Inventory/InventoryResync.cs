namespace Zenith.Gameplay.Inventory;

/// <summary>
/// Resends every store a refused inventory action may have left stale on the client: the player's inventory, the UI slots and the
/// container in view. Game loop only: it reads authoritative stores and refreshes the per-session stack ids (ADR §183).
/// </summary>
static class InventoryResync
{
    public static void Send(Player.Player player, World.World world)
    {
        var protocol = player.Client.Inventory;
        protocol.SendInventoryContent(player.Inventory);
        protocol.SendUiInventoryContent(player);
        if (player.Windows.OpenContainer is { Container: { } open } window)
            open.SendContent(protocol, window.WindowId);
    }
}
