using Zenith.Packets;
using Zenith.Session;

namespace Zenith.Protocol;

/// <summary>Transmits already-projected Bedrock command metadata.</summary>
sealed class CommandProtocol
{
    private readonly NetworkSession _session;
    public CommandProtocol(NetworkSession session) => _session = session;
    public void SendAvailableCommands(AvailableCommandsPacket packet) => _session.SendDataPacket(packet);

    /// <summary>
    /// The commands this session's player may run right now: each is listed only when the authority grants every node it needs, so the
    /// list always matches what execution would allow (ADR §215). Sent at join and again when the player's permissions change.
    /// </summary>
    public void SendAvailableCommands()
    {
        if (_session.Player is not { } player) return;
        var context = _session.Context;
        SendAvailableCommands(BedrockCommandAdapter.CreateMetadata(context.Commands.Catalog, node => context.Permissions.Has(player.Principal, node)));
    }
}
