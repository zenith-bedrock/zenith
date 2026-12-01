using Xunit;
using Zenith.Gameplay.Commands;
using Zenith.Gameplay.Entities;
using Zenith.Gameplay.Permissions;
using Zenith.Gameplay.Replication;
using Zenith.Player;

namespace Zenith.Tests;

/// <summary>
/// ADR §213: a command whose effect happens on a later tick is answered once, by the owner that applies or refuses it, with the
/// CommandOutput that echoes the request's origin (a chat-typed line gets a system message). Nothing is answered with a toast.
/// </summary>
public sealed class DeferredCommandAnswerTests
{
    private static readonly CommandRequestOrigin Origin = new(Guid.NewGuid(), "req-9", 77);

    private static void RunLine(IntentTestFixture fx, Player.Player player, string line, CommandRequestOrigin? origin)
    {
        Assert.True(player.Intents.SubmitCommand(line, origin));
        new CommandSystem(fx.Context.Commands).Tick(fx.Clock, fx.Players.Online);
    }

    [Fact]
    public void An_accepted_command_is_answered_once_when_its_owner_applies_it_not_when_it_is_queued()
    {
        var fx = new IntentTestFixture();
        var admin = fx.AddOperator("admin");
        var client = new RecordingClientChannel();
        admin.AttachClient(client);

        RunLine(fx, admin, "/gamemode creative", Origin);
        Assert.Equal(0, client.Count("SendCommandOutput")); // queued: nothing to say yet

        fx.CreateEntityCommandSystem().Tick(fx.Clock, fx.Players.Online);

        var answer = Assert.Single(client.Of("SendCommandOutput"));
        Assert.Equal(Origin, answer[0]);
        Assert.Equal(true, answer[1]);
        Assert.Contains("1 target", (string)answer[2]!);

        new GameModeSystem(fx.Context.Gate).Tick(fx.Clock, fx.Players.Online);
        Assert.Equal(1, client.Count("SendCommandOutput")); // applying the mode says nothing more
        Assert.Equal(0, client.Count("SendToast"));
        Assert.Equal(0, client.Count("SendSystem"));
    }

    [Fact]
    public void A_deferred_command_that_reached_nobody_answers_with_a_failure()
    {
        var fx = new IntentTestFixture();
        var admin = fx.AddOperator("admin");
        var client = new RecordingClientChannel();
        admin.AttachClient(client);

        RunLine(fx, admin, "/effect @e[type=zombie] poison", Origin);
        fx.CreateEntityCommandSystem().Tick(fx.Clock, fx.Players.Online);

        var answer = Assert.Single(client.Of("SendCommandOutput"));
        Assert.Equal(false, answer[1]);
        Assert.Equal("No targets matched.", answer[2]);
    }

    [Fact]
    public void A_chat_typed_line_has_no_request_so_its_deferred_answer_is_a_system_message()
    {
        var fx = new IntentTestFixture();
        var admin = fx.AddOperator("admin");
        var client = new RecordingClientChannel();
        admin.AttachClient(client);

        RunLine(fx, admin, "/gamemode creative", origin: null);
        Assert.Equal(0, client.Count("SendSystem"));
        fx.CreateEntityCommandSystem().Tick(fx.Clock, fx.Players.Online);

        Assert.Equal(1, client.Count("SendSystem"));
        Assert.Equal(0, client.Count("SendCommandOutput"));
    }

    [Fact]
    public void A_summon_answers_when_it_spawns_and_when_the_owner_refuses_it()
    {
        var fx = new IntentTestFixture();
        var admin = fx.AddOperator("admin");
        var client = new RecordingClientChannel();
        admin.AttachClient(client);
        var spawner = new MobSpawner(fx.Context.Gate);
        var spawned = 0;
        spawner.Register("zombie", (_, _, _) => spawned++);
        var commands = new CommandRuntime(fx.Players, fx.Context.Permissions, spawner: spawner);
        var system = new CommandSystem(commands);

        Assert.True(admin.Intents.SubmitCommand("/summon zombie", Origin));
        system.Tick(fx.Clock, fx.Players.Online);
        Assert.Equal(0, client.Count("SendCommandOutput"));
        spawner.Tick(fx.Clock, fx.Players.Online);
        var done = Assert.Single(client.Of("SendCommandOutput"));
        Assert.Equal((Origin, true), (done[0], done[1]));
        Assert.Equal(1, spawned);

        Assert.True(admin.Intents.SubmitCommand("/summon zombie", Origin));
        system.Tick(fx.Clock, fx.Players.Online);
        fx.Context.Permissions.Replace(PermissionPolicy.Empty); // revoked between the command and the tick
        spawner.Tick(fx.Clock, fx.Players.Online);

        var refused = client.Of("SendCommandOutput").Last();
        Assert.Equal((Origin, false, "You do not have permission."), (refused[0], refused[1], refused[2]));
        Assert.Equal(1, spawned);
    }

    [Fact]
    public void A_caller_who_left_before_the_owner_ran_is_not_answered()
    {
        var fx = new IntentTestFixture();
        var admin = fx.AddOperator("admin");
        var client = new RecordingClientChannel();
        admin.AttachClient(client);

        RunLine(fx, admin, "/gamemode creative", Origin);
        fx.Players.Remove(admin);
        fx.CreateEntityCommandSystem().Tick(fx.Clock, fx.Players.Online);

        Assert.Equal(0, client.Count("SendCommandOutput"));
    }

    [Fact]
    public void Changing_someone_elses_mode_tells_the_target_in_chat_and_changing_your_own_says_nothing_to_you()
    {
        var fx = new IntentTestFixture();
        var admin = fx.AddOperator("admin");
        var target = fx.AddInGamePlayer("target");
        var adminClient = new RecordingClientChannel();
        var targetClient = new RecordingClientChannel();
        admin.AttachClient(adminClient);
        target.AttachClient(targetClient);

        RunLine(fx, admin, $"/gamemode creative {target.Username}", Origin);
        RunLine(fx, admin, "/gamemode creative", Origin);
        fx.CreateEntityCommandSystem().Tick(fx.Clock, fx.Players.Online);
        new GameModeSystem(fx.Context.Gate).Tick(fx.Clock, fx.Players.Online);

        Assert.Equal(GameMode.Creative, target.GameMode);
        Assert.Equal("Your game mode has been updated to Creative", Assert.Single(targetClient.Of("SendSystem"))[0]);
        Assert.Equal(0, adminClient.Count("SendSystem"));
        Assert.Equal(0, targetClient.Count("SendToast") + adminClient.Count("SendToast"));
    }
}
