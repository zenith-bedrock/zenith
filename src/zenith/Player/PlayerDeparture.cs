using Zenith.Event;

namespace Zenith.Player;

/// <summary>
/// The connection of <paramref name="Player"/> closed. Handed from the network thread to the game loop, which decides what the
/// departure means for the world (ADR §183): whether the player had entered it, what peers are told, what is persisted.
/// </summary>
readonly record struct ClosedConnection(Player Player, PlayerLeaveReason Reason);

/// <summary>A departure the loop has applied, waiting for the presence step at the end of the tick.</summary>
readonly record struct AppliedDeparture(Player Player, PlayerLeaveReason Reason, bool WasInGame);
