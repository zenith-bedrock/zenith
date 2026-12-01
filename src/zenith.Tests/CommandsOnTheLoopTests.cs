using Xunit;
using Zenith.Gameplay.Commands;

namespace Zenith.Tests;

/// <summary>
/// ADR §205: a command line is recorded by the session handler and run by <see cref="CommandSystem"/> on the game loop, so command
/// handlers (weather, the caller's position) touch loop-owned state only from the loop.
/// </summary>
public sealed class CommandsOnTheLoopTests
{
    [Fact]
    public void A_submitted_command_runs_on_the_loops_tick_and_answers_the_sender()
    {
        var fx = new IntentTestFixture();
        var player = fx.AddInGamePlayer("commander");
        var client = new RecordingClientChannel();
        player.AttachClient(client);

        Assert.True(player.Intents.SubmitCommand("/help"));
        Assert.Equal(0, client.Count("SendToast")); // recorded, not run

        new CommandSystem(fx.Context.Commands).Tick(fx.Clock, fx.Players.Online);

        Assert.Equal(1, client.Count("SendToast"));
    }

    [Fact]
    public void A_player_cannot_queue_commands_without_bound()
    {
        var fx = new IntentTestFixture();
        var player = fx.AddInGamePlayer("spammer");
        for (var i = 0; i < Zenith.Player.PlayerIntents.MaxPendingCommands; i++)
            Assert.True(player.Intents.SubmitCommand("/help"));
        Assert.False(player.Intents.SubmitCommand("/help"));
    }

    [Fact]
    public void No_session_handler_runs_a_command()
    {
        var handlers = Directory.EnumerateFiles(RepoPaths.Source("Session", "Handler"), "*.cs");
        Assert.DoesNotContain(handlers, file => File.ReadAllText(file).Contains("Commands.Execute(", StringComparison.Ordinal));
    }
}
