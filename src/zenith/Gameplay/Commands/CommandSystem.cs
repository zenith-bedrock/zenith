using Zenith.Gameplay.Runtime;

namespace Zenith.Gameplay.Commands;

/// <summary>
/// Runs the command lines players sent, on the game loop (ADR §205). A command handler reads and writes loop-owned state: the
/// weather, the caller's position, the rules and the entities it targets. Run on the network threads, two transports could run
/// commands at once against the loop. The session handler only records the line. The result answers the CommandRequest with a
/// CommandOutput, as BDS does (ADR §211); a slash line typed in chat has no request to answer, so it gets a system message.
/// </summary>
[GameSystem("commands")]
sealed class CommandSystem(CommandRuntime commands) : IGameSystem
{
    public void Tick(GameClock clock, IReadOnlyList<global::Zenith.Player.Player> online)
    {
        foreach (var player in online)
        {
            if (!player.IsInGame) continue;
            while (player.Intents.TryConsumeCommand(out var request))
            {
                var feedback = commands.Execute(player, request.Line);
                if (request.Origin is { } origin)
                    player.Client.Chat.SendCommandOutput(origin, feedback.Outcome != CommandOutcome.Rejected, feedback.Message);
                else
                    player.Client.Chat.SendSystem(feedback.Message);
            }
        }
    }
}
