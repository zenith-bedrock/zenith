using Zenith.Gameplay.Replication;

namespace Zenith.Gameplay.WorldInteraction.Portals;

/// <summary>
/// Moves a player from one dimension to another, on the loop (ADR §303), as Falcon's <c>changePlayerLevel</c> and BDS do it:
/// <list type="number">
/// <item>the old dimension's players lose the traveller, and the traveller's chunks there are released;</item>
/// <item>the player is placed in the destination and the client is sent ChangeDimension: it drops its terrain and actors and loads;</item>
/// <item>the destination's chunk stream sends the new terrain (the player is now in its list);</item>
/// <item>when the client says the change is done (PlayerAction <c>DimensionChangeSuccess</c>), it is pinned where it stands and paired
/// with the destination's players.</item>
/// </list>
/// Client movement is ignored from the change until the client answers the teleport that completes it.
/// </summary>
static class DimensionTravel
{
    public static void Begin(Player.Player player, World.World destination, float x, float y, float z,
        IReadOnlyList<Player.Player> online, bool respawn = false)
    {
        var origin = player.World;
        foreach (var peer in online)
            if (peer.IsInGame && !ReferenceEquals(peer, player) && peer.SharesDimensionWith(player))
                peer.Client.Entity.SendRemoveActor(player.RuntimeId);

        foreach (var (chunkX, chunkZ) in player.Chunks.ForgetAll())
            origin.ChunkResidency.Release(chunkX, chunkZ);

        player.MoveToDimension(destination, x, y, z);
        player.BeginTeleport();
        player.BeginDimensionChange();
        player.Client.World.SendChangeDimension(destination.Dimension.WireId, x, y, z, respawn);
    }

    /// <summary>The client has loaded the destination: pin it where it stands and pair it with the players already there.</summary>
    public static void Complete(Player.Player player, IReadOnlyList<Player.Player> online)
    {
        player.CompleteDimensionChange();
        player.Client.Entity.SendMovePlayerTeleport(
            entityRuntimeId: (ulong)player.RuntimeId,
            x: player.PositionX,
            y: player.PositionY,
            z: player.PositionZ,
            pitch: player.Pitch,
            yaw: player.Yaw,
            headYaw: player.HeadYaw);
        foreach (var peer in online)
        {
            if (!peer.IsInGame || ReferenceEquals(peer, player) || !PlayerVisibility.SameDimension(peer, player)) continue;
            peer.Client.Entity.SendPlayerActorOf(player);
            player.Client.Entity.SendPlayerActorOf(peer);
        }
    }
}
