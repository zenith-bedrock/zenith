using Zenith.Player;

namespace Zenith.Gameplay.Inventory;

/// <summary>
/// Closing windows and finding a container's viewers, the same way for every container (ADR §188): a client close, withdrawn access,
/// death, disconnect and a broken block all end here.
/// </summary>
static class ContainerWindows
{
    /// <summary>
    /// Closes the player's open window, whatever it is: the container's viewer state is released (a chest lid may close), the session
    /// is cleared and, when <paramref name="tellClient"/>, the client is told. A dead or departed client is not told.
    /// </summary>
    public static void Close(Player.Player player, IReadOnlyList<Player.Player> online, bool tellClient)
    {
        if (!player.Windows.TryClearOpenContainer(out var closed)) return;
        closed.Container?.RemoveViewer(player, online);
        if (!tellClient) return;
        player.Client.Inventory.EndOpenContainerSession();
        player.Client.Inventory.SendContainerClose(closed.WindowId, closed.WindowType);
    }

    /// <summary>The block at the cell went away: every player with a window on a container covering it has that window closed.</summary>
    public static void CloseAllCovering(int x, int y, int z, IReadOnlyList<Player.Player> online)
    {
        foreach (var peer in online)
            if (peer.Windows.OpenBlockContainer is { } open && open.Covers(x, y, z))
                Close(peer, online, tellClient: true);
    }

    /// <summary>Other in-game players looking into the same storage as <paramref name="container"/>.</summary>
    public static IEnumerable<Player.Player> OtherViewers(IBlockContainer container, Player.Player actor, IReadOnlyList<Player.Player> online)
    {
        foreach (var peer in online)
        {
            if (!peer.IsInGame || peer.RuntimeId == actor.RuntimeId) continue;
            if (peer.Windows.OpenBlockContainer is { } open && open.SharesStorageWith(container)) yield return peer;
        }
    }

    /// <summary>Sends the container's content to every other viewer, each in their own window.</summary>
    public static void SendToOtherViewers(IBlockContainer container, Player.Player actor, IReadOnlyList<Player.Player> online)
    {
        foreach (var peer in OtherViewers(container, actor, online))
            if (peer.Windows.OpenContainer is { Container: { } open } session)
                open.SendContent(peer.Client.Inventory, session.WindowId);
    }
}
