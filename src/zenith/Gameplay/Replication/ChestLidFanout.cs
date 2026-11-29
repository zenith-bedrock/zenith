using Zenith.Gameplay.Ports;
using Zenith.Player;
using Zenith.World;

namespace Zenith.Gameplay.Replication;

/// <summary>
/// Fan-out chest lid BlockEvents (ADR §28 / §56). Protocol stays session-scoped;
/// recipients = subject + InGame peers who <see cref="PlayerChunkTracker.Knows"/> the column.
/// Double-chest fans both cells.
/// </summary>
static class ChestLidFanout
{
    public static void Open(
        IReadOnlyList<Player.Player> online,
        IClientChannel subject,
        int blockX,
        int blockY,
        int blockZ)
    {
        subject.World.SendChestLidOpen(blockX, blockY, blockZ);
        FanPeers(online, subject, blockX, blockY, blockZ, open: true);
    }

    public static void Close(
        IReadOnlyList<Player.Player> online,
        IClientChannel subject,
        int blockX,
        int blockY,
        int blockZ)
    {
        subject.World.SendChestLidClose(blockX, blockY, blockZ);
        FanPeers(online, subject, blockX, blockY, blockZ, open: false);
    }

    private static void FanPeers(
        IReadOnlyList<Player.Player> online,
        IClientChannel subject,
        int blockX,
        int blockY,
        int blockZ,
        bool open)
    {
        if (online.Count < 2) return;

        var cx = PlayerChunkTracker.BlockToChunk(blockX);
        var cz = PlayerChunkTracker.BlockToChunk(blockZ);

        foreach (var peer in online)
        {
            if (ReferenceEquals(peer.Client, subject) || !peer.IsInGame) continue;
            if (!peer.Chunks.Knows(cx, cz)) continue;

            if (open)
                peer.Client.World.SendChestLidOpen(blockX, blockY, blockZ);
            else
                peer.Client.World.SendChestLidClose(blockX, blockY, blockZ);
        }
    }
}
