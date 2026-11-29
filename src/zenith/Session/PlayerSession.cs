namespace Zenith.Session;

/// <summary>
/// The session layer's view of a player's connection (ADR §184). The domain <see cref="Player.Player"/> holds only its
/// <see cref="Gameplay.Ports.IClientChannel"/>; code that needs the concrete <see cref="NetworkSession"/> (the chunk stream, the protocol
/// modules, the relays) lives in the session and protocol layers and imports this namespace. Gameplay never does.
/// </summary>
static class PlayerSession
{
    extension(Player.Player player)
    {
        /// <summary>The network session this player was created with. Throws for a player whose connection is not a network session.</summary>
        public NetworkSession Session => player.Connection as NetworkSession
            ?? throw new InvalidOperationException($"Player '{player.Username}' has no network session (its connection is {player.Connection.GetType().Name}).");
    }
}
