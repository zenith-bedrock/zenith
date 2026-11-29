using Zenith.Gameplay.Runtime;

namespace Zenith.Gameplay.Replication;

/// <summary>
/// Applies closed connections on the game loop, first thing in the tick (ADR §183). The network thread only removes the player from
/// the online registry and queues the closed connection; here the loop decides whether the player had entered the world, tells the
/// peers, clears the player's place in the world, and hands the container release and the save to the inventory step. Because this
/// runs on the loop before anything else, a departure can never interleave with an arrival announced by the chunk stream.
/// </summary>
[GameSystem("departure")]
sealed class DepartureSystem(Player.PlayerManager players) : IGameSystem
{
    public void Tick(GameClock clock, IReadOnlyList<Player.Player> online)
    {
        while (players.TryConsumeClosedConnection(out var closed))
        {
            var player = closed.Player;
            var wasInGame = player.IsInGame;
            if (wasInGame)
                PlayerVisibility.AnnounceLeave(player, online);

            player.IsInGame = false;
            player.IsSpawning = false;

            // Released and saved by InventorySystem later this tick, against the authoritative state it owns.
            players.SubmitDisconnectedContainerCleanup(player);
            // An ephemeral login uuid is not saved, so it does not litter inv:/pd: (ADR §60).
            if (player.IdentityStable)
                players.SubmitDisconnectedInventoryPersist(player);

            players.RecordAppliedDeparture(new Player.AppliedDeparture(player, closed.Reason, wasInGame));
        }
    }
}
