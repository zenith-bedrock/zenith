using Zenith.Gameplay.Runtime;

namespace Zenith.Gameplay.Commands;

/// <summary>
/// Runs the command lines players sent, on the game loop (ADR §205). A command handler reads and writes loop-owned state: the
/// weather, the caller's position, the rules and the entities it targets. Run on the network threads, two transports could run
/// commands at once against the loop. The session handler only records the line. The result answers the CommandRequest with a
/// CommandOutput, as BDS does (ADR §211); a slash line typed in chat has no request to answer, so it gets a system message. A command
/// whose effect happens on a later tick is answered once, by the owner that applies or refuses it (ADR §213), not here.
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
                var feedback = commands.Execute(player, request.Line, request.Origin);
                // An accepted command queued work that carries this request's reply: its owner answers once, with the real outcome.
                if (feedback.Outcome == CommandOutcome.Accepted) continue;
                CommandAnswers.Send(player, request.Origin, feedback.Outcome != CommandOutcome.Rejected, feedback.Message);
            }
        }
    }
}
