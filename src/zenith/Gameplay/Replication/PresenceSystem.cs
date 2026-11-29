using Zenith.Event;
using Zenith.Gameplay.Runtime;

namespace Zenith.Gameplay.Replication;

/// <summary>
/// Publishes departures as facts at the end of the tick, after the systems that finish a departed player's work (container release,
/// inventory persistence), so the facts mean the departure is complete. Both facts are published on the game loop (ADR §183).
/// </summary>
[GameSystem("presence")]
sealed class PresenceSystem(Player.PlayerManager players, EventBus events) : IGameSystem
{
    public void Tick(GameClock clock, IReadOnlyList<Player.Player> online)
    {
        while (players.TryConsumeAppliedDeparture(out var departure))
        {
            var player = departure.Player;
            events.Publish(new PlayerQuitEvent(player, departure.WasInGame));
            if (departure.WasInGame)
            {
                events.Publish(new PlayerLeftWorld(
                    player.Uuid, player.Username, player.RuntimeId, departure.Reason, clock.CurrentTick));
            }
        }
    }
}
