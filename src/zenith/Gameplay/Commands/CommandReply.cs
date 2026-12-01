using Zenith.Gameplay.Permissions;
using Zenith.Player;

namespace Zenith.Gameplay.Commands;

/// <summary>
/// Whom a command's answer goes to, as values only (ADR §213, ADR §49): the caller's login, and the CommandRequest it came from
/// (null for a slash line typed in chat, which has no request to answer). Work a command queues carries one, so the owner that
/// applies or refuses it can answer on a later tick.
/// </summary>
readonly record struct CommandReply(Principal Caller, CommandRequestOrigin? Origin);

/// <summary>
/// Sends a command's one answer: a CommandOutput that echoes the request's origin, or a system message for a chat-typed line
/// (ADR §211, ADR §213). Loop only, like everything that touches a client.
/// </summary>
sealed class CommandAnswers(PlayerManager players)
{
    /// <summary>Answers <paramref name="player"/>'s request: the player is the caller, so there is nothing to look up.</summary>
    public static void Send(Player.Player player, CommandRequestOrigin? origin, bool success, string message)
    {
        if (origin is { } request) player.Client.Chat.SendCommandOutput(request, success, message);
        else player.Client.Chat.SendSystem(message);
    }

    /// <summary>
    /// Answers a deferred command: finds the caller again by value and tells them. Nothing happens when they have left since (the
    /// same login must still be online, so a later login that reused the identity hears nothing).
    /// </summary>
    public void Answer(in CommandReply reply, bool success, string message)
    {
        if (players.GetByRuntimeId(reply.Caller.SessionId) is { IsInGame: true } caller && caller.Uuid == reply.Caller.Subject)
            Send(caller, reply.Origin, success, message);
    }
}
