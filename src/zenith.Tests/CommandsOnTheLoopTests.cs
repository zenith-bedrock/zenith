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
        Assert.Equal(0, client.Count("SendSystem")); // recorded, not run

        new CommandSystem(fx.Context.Commands).Tick(fx.Clock, fx.Players.Online);

        Assert.Equal(1, client.Count("SendSystem")); // a chat slash line has no request to answer
    }

    /// <summary>ADR §211: a CommandRequest is answered with a CommandOutput that echoes its origin, as BDS does.</summary>
    [Fact]
    public void A_command_request_is_answered_with_its_origin()
    {
        var fx = new IntentTestFixture();
        var player = fx.AddInGamePlayer("requester");
        var client = new RecordingClientChannel();
        player.AttachClient(client);
        var origin = new Zenith.Player.CommandRequestOrigin(Guid.NewGuid(), "req-7", 42);

        Assert.True(player.Intents.SubmitCommand("/help", origin));
        Assert.True(player.Intents.SubmitCommand("/no-such-command", origin));
        new CommandSystem(fx.Context.Commands).Tick(fx.Clock, fx.Players.Online);

        var answers = client.Of("SendCommandOutput").ToArray();
        Assert.Equal(2, answers.Length);
        Assert.All(answers, a => Assert.Equal(origin, a[0]));
        Assert.Equal(true, answers[0][1]);
        Assert.Equal(false, answers[1][1]); // unknown command: not a success
        Assert.Equal(0, client.Count("SendToast"));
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
