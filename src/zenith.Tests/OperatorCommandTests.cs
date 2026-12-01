using System.Net;
using Xunit;
using Zenith.Binary;
using Zenith.Gameplay.Commands;
using Zenith.Gameplay.Permissions;
using Zenith.Packets;
using Zenith.Player;
using Zenith.Raknet.Enumerator;
using Zenith.Raknet.Network;
using Zenith.Session;

namespace Zenith.Tests;

/// <summary>
/// ADR §214 and §215: <c>/op</c> and <c>/deop</c> change who is an operator at runtime, keep the change across restarts, refuse an identity
/// the server cannot vouch for, and tell the target's client its new permission level and command list.
/// </summary>
public sealed class OperatorCommandTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "zenith-op-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_directory, recursive: true); } catch (IOException) { }
    }

    private string OperatorFile => Path.Combine(_directory, OperatorStore.FileName);

    private static Player.Player Authenticated(IntentTestFixture fx, string name) =>
        fx.AddPlayer(name, GameMode.Survival, isInGame: true, IdentityTrust.Authenticated);

    // ---- the command

    [Fact]
    public void Op_makes_an_online_verified_player_an_operator_and_deop_takes_it_back()
    {
        var fx = new IntentTestFixture();
        var admin = fx.AddOperator("admin");
        var target = Authenticated(fx, "newcomer");
        Assert.False(fx.Context.Permissions.IsOperator(target.Principal));

        var opped = fx.Context.Commands.Execute(admin, "/op newcomer");
        Assert.Equal(CommandOutcome.Applied, opped.Outcome);
        Assert.StartsWith("Opped: newcomer", opped.Message);
        Assert.True(fx.Context.Permissions.IsOperator(target.Principal));
        Assert.True(fx.Context.Permissions.Has(target.Principal, PermissionNodes.GameModeSelf)); // a granted-by-operator node follows at once

        var deopped = fx.Context.Commands.Execute(admin, "/deop newcomer");
        Assert.Equal(CommandOutcome.Applied, deopped.Outcome);
        Assert.StartsWith("De-opped: newcomer", deopped.Message);
        Assert.False(fx.Context.Permissions.IsOperator(target.Principal));
    }

    [Fact]
    public void A_player_who_is_not_an_operator_cannot_run_op_or_deop()
    {
        var fx = new IntentTestFixture();
        var plain = Authenticated(fx, "plain");
        var target = Authenticated(fx, "target");

        Assert.Equal("You do not have permission.", fx.Context.Commands.Execute(plain, "/op target").Message);
        Assert.Equal("You do not have permission.", fx.Context.Commands.Execute(plain, "/op plain").Message);
        Assert.Equal("You do not have permission.", fx.Context.Commands.Execute(plain, "/deop target").Message);
        Assert.False(fx.Context.Permissions.IsOperator(target.Principal));
        Assert.False(fx.Context.Permissions.IsOperator(plain.Principal));
    }

    [Fact]
    public void Op_and_deop_are_offered_only_to_those_who_may_run_them()
    {
        var fx = new IntentTestFixture();
        var admin = fx.AddOperator("admin");
        var plain = Authenticated(fx, "plain");

        Assert.Contains("op", fx.Context.Commands.Suggest(admin, ""));
        Assert.Contains("deop", fx.Context.Commands.Suggest(admin, ""));
        Assert.DoesNotContain("op", fx.Context.Commands.Suggest(plain, ""));
        Assert.DoesNotContain("deop", fx.Context.Commands.Suggest(plain, ""));
    }

    [Fact]
    public void An_identity_the_server_cannot_vouch_for_is_refused_with_a_clear_message()
    {
        var fx = new IntentTestFixture();
        var admin = fx.AddOperator("admin");
        var ephemeral = fx.AddPlayer("ghost", GameMode.Survival, isInGame: true, IdentityTrust.Ephemeral);
        var selfAsserted = fx.AddPlayer("claimant", GameMode.Survival, isInGame: true, IdentityTrust.SelfAsserted);

        var first = fx.Context.Commands.Execute(admin, "/op ghost");
        var second = fx.Context.Commands.Execute(admin, "/op claimant");

        Assert.Equal(CommandOutcome.Rejected, first.Outcome);
        Assert.Equal("ghost cannot be an operator: the server cannot verify who they are.", first.Message);
        Assert.Equal(CommandOutcome.Rejected, second.Outcome);
        Assert.False(fx.Context.Permissions.Policy.IsOperator(ephemeral.Uuid));
        Assert.False(fx.Context.Permissions.Policy.IsOperator(selfAsserted.Uuid));
    }

    [Fact]
    public void A_self_asserted_identity_can_be_opped_when_the_policy_trusts_it()
    {
        var fx = new IntentTestFixture();
        var admin = fx.AddOperator("admin");
        var claimant = fx.AddPlayer("claimant", GameMode.Survival, isInGame: true, IdentityTrust.SelfAsserted);
        fx.Context.Permissions.Replace(PermissionPolicy.Create(
            fx.Context.Permissions.Registry, [admin.Uuid.ToString()], null, null, trustSelfAsserted: true));

        Assert.StartsWith("Opped: claimant", fx.Context.Commands.Execute(admin, "/op claimant").Message);
        Assert.True(fx.Context.Permissions.IsOperator(claimant.Principal));
    }

    [Fact]
    public void Op_says_so_when_nothing_would_change_and_when_the_player_is_not_online()
    {
        var fx = new IntentTestFixture();
        var admin = fx.AddOperator("admin");
        var target = Authenticated(fx, "target");

        Assert.Equal("target is not an operator.", fx.Context.Commands.Execute(admin, "/deop target").Message);
        fx.Context.Commands.Execute(admin, "/op target");
        Assert.Equal("target is already an operator.", fx.Context.Commands.Execute(admin, "/op target").Message);
        Assert.Equal(CommandOutcome.Rejected, fx.Context.Commands.Execute(admin, "/op nobody").Outcome);
    }

    [Fact]
    public void An_operator_can_be_deopped_by_the_runtime_list_even_when_the_configuration_names_them()
    {
        var fx = new IntentTestFixture();
        var admin = fx.AddOperator("admin");
        var second = fx.AddOperator("second");

        Assert.StartsWith("De-opped: second", fx.Context.Commands.Execute(admin, "/deop second").Message);
        Assert.False(fx.Context.Permissions.IsOperator(second.Principal));
        Assert.True(fx.Context.Permissions.IsOperator(admin.Principal));

        // A reload of the configured policy does not bring a de-opped operator back.
        fx.Context.Permissions.Replace(PermissionPolicy.Create(
            fx.Context.Permissions.Registry, [admin.Uuid.ToString(), second.Uuid.ToString()], null, null, false));
        Assert.False(fx.Context.Permissions.IsOperator(second.Principal));
    }

    [Fact]
    public void Without_a_data_directory_the_change_is_said_to_last_until_restart()
    {
        var fx = new IntentTestFixture();
        var admin = fx.AddOperator("admin");
        Authenticated(fx, "target");

        Assert.False(fx.Context.Permissions.PersistsOperators);
        Assert.Equal("Opped: target (until restart)", fx.Context.Commands.Execute(admin, "/op target").Message);
    }

    // ---- persistence

    private static PermissionAuthority Authority(IEnumerable<Guid> configured, OperatorStore? store, bool trustSelfAsserted = false)
    {
        var registry = new PermissionRegistry();
        PermissionNodes.RegisterBuiltIns(registry);
        return new PermissionAuthority(
            registry, PermissionPolicy.Create(registry, configured.Select(id => id.ToString()), null, null, trustSelfAsserted), store);
    }

    [Fact]
    public void An_opped_player_is_still_an_operator_after_the_policy_is_rebuilt_from_disk()
    {
        var player = Guid.NewGuid();
        var first = Authority([], new OperatorStore(OperatorFile));
        Assert.True(first.SetOperator(player, "newcomer", isOperator: true));
        Assert.True(File.Exists(OperatorFile));

        var restarted = Authority([], new OperatorStore(OperatorFile));

        Assert.True(restarted.Policy.IsOperator(player));
        Assert.True(restarted.PersistsOperators);
    }

    [Fact]
    public void A_deopped_configured_operator_stays_deopped_after_a_restart_and_the_configuration_is_left_alone()
    {
        var listed = Guid.NewGuid();
        var kept = Guid.NewGuid();
        var first = Authority([listed, kept], new OperatorStore(OperatorFile));
        Assert.True(first.SetOperator(listed, "listed", isOperator: false));

        var restarted = Authority([listed, kept], new OperatorStore(OperatorFile));

        Assert.False(restarted.Policy.IsOperator(listed));
        Assert.True(restarted.Policy.IsOperator(kept));
        // Opping again takes the de-op back out of the file, so a later restart does not undo it.
        Assert.True(restarted.SetOperator(listed, "listed", isOperator: true));
        Assert.True(Authority([listed, kept], new OperatorStore(OperatorFile)).Policy.IsOperator(listed));
    }

    [Fact]
    public void Setting_the_state_a_player_already_has_changes_and_writes_nothing()
    {
        var player = Guid.NewGuid();
        var authority = Authority([player], new OperatorStore(OperatorFile));

        Assert.False(authority.SetOperator(player, "p", isOperator: true));
        Assert.False(authority.SetOperator(Guid.NewGuid(), "q", isOperator: false));
        Assert.False(File.Exists(OperatorFile));
    }

    [Fact]
    public void A_runtime_change_keeps_the_grants_denies_and_trust_of_the_configured_policy()
    {
        var registry = new PermissionRegistry();
        PermissionNodes.RegisterBuiltIns(registry);
        var subject = Guid.NewGuid();
        var authority = new PermissionAuthority(registry, PermissionPolicy.Create(
            registry, [],
            new Dictionary<string, List<string>> { [subject.ToString()] = [PermissionNodes.Weather] },
            new Dictionary<string, List<string>> { [subject.ToString()] = [PermissionNodes.Kill] },
            trustSelfAsserted: true));

        authority.SetOperator(Guid.NewGuid(), "someone", isOperator: true);

        var policy = authority.Policy;
        Assert.True(policy.TrustSelfAsserted);
        Assert.True(policy.IsGranted(subject, PermissionNodes.Weather));
        Assert.True(policy.IsDenied(subject, PermissionNodes.Kill));
    }

    [Fact]
    public void A_file_that_is_not_an_operator_list_stops_the_boot_instead_of_guessing()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(OperatorFile, "{ \"opped\": [ { \"uuid\": \"not-a-uuid\" } ] }");

        Assert.Throws<InvalidOperationException>(() => Authority([], new OperatorStore(OperatorFile)));
    }

    [Fact]
    public void When_the_list_cannot_be_saved_the_command_refuses_and_nothing_changes()
    {
        var fx = new IntentTestFixture();
        var admin = fx.AddOperator("admin");
        var target = Authenticated(fx, "target");
        Directory.CreateDirectory(_directory);
        var blocker = Path.Combine(_directory, "blocker");
        File.WriteAllText(blocker, "a file where a directory is needed");
        var authority = Authority([admin.Uuid], new OperatorStore(Path.Combine(blocker, OperatorStore.FileName)));
        var commands = new CommandRuntime(fx.Players, authority);

        var feedback = commands.Execute(admin, "/op target");

        Assert.Equal(CommandOutcome.Rejected, feedback.Outcome);
        Assert.Equal("The operator list could not be saved; nothing changed.", feedback.Message);
        Assert.False(authority.IsOperator(target.Principal));
    }

    // ---- telling the target (ADR §215)

    [Fact]
    public void The_target_is_sent_its_abilities_its_command_list_and_a_message_when_opped_and_when_deopped()
    {
        var fx = new IntentTestFixture();
        var admin = fx.AddOperator("admin");
        var target = Authenticated(fx, "target");
        var client = new RecordingClientChannel();
        target.AttachClient(client);

        fx.Context.Commands.Execute(admin, "/op target");

        var abilities = Assert.Single(client.Of("SendLocalAbilities"));
        Assert.Equal(target.RuntimeId, abilities[0]);
        Assert.Equal((int)GameMode.Survival, abilities[1]);
        Assert.Equal(1, client.Count("SendAvailableCommands"));
        Assert.Equal("You have been opped", Assert.Single(client.Of("SendSystem"))[0]);

        fx.Context.Commands.Execute(admin, "/deop target");

        Assert.Equal(2, client.Count("SendLocalAbilities"));
        Assert.Equal(2, client.Count("SendAvailableCommands"));
        Assert.Equal("You have been de-opped", client.Of("SendSystem").Last()[0]);
    }

    [Fact]
    public void Someone_who_ops_themselves_gets_the_refresh_but_not_the_chat_message()
    {
        var fx = new IntentTestFixture();
        var admin = fx.AddOperator("admin");
        var client = new RecordingClientChannel();
        admin.AttachClient(client);

        fx.Context.Commands.Execute(admin, "/deop admin");

        Assert.Equal(1, client.Count("SendLocalAbilities"));
        Assert.Equal(1, client.Count("SendAvailableCommands"));
        Assert.Equal(0, client.Count("SendSystem"));
    }

    [Fact]
    public void A_refused_command_tells_the_target_nothing()
    {
        var fx = new IntentTestFixture();
        var admin = fx.AddOperator("admin");
        var ghost = fx.AddPlayer("ghost", GameMode.Survival, isInGame: true, IdentityTrust.Ephemeral);
        var client = new RecordingClientChannel();
        ghost.AttachClient(client);

        fx.Context.Commands.Execute(admin, "/op ghost");

        Assert.Empty(client.Calls);
    }

    [Fact]
    public void The_abilities_the_target_is_sent_carry_the_new_permission_level_and_the_command_list_follows_it()
    {
        var fx = new IntentTestFixture();
        var admin = fx.AddOperator("admin");
        var target = Authenticated(fx, "target");
        Drain(fx);

        fx.Context.Commands.Execute(admin, "/op target");
        foreach (var player in fx.Players.Online) player.Session.Transport.FlushOutgoing();
        var ids = ReadPacketIds(fx, target.Session.RakSession().EndPoint);

        Assert.Contains((int)ProtocolInfo.UPDATE_ABILITIES_PACKET, ids);
        // The command list is the one packet here too big for a single RakNet frame; it travels split (marked -1 by the reader).
        Assert.Contains(SplitFrame, ids);
        Assert.Contains((int)ProtocolInfo.TEXT_PACKET, ids);
        // The level is read when the packet is built, after the policy changed, and the list is built from the same authority.
        Assert.Equal(AbilityBits.PlayerPermissionOperator,
            UpdateAbilitiesPacket.Create(target.RuntimeId, 0, isOperator: fx.Context.Permissions.IsOperator(target.Principal)).PlayerPermission);
        var listed = BedrockCommandAdapter
            .CreateMetadata(fx.Context.Commands.Catalog, node => fx.Context.Permissions.Has(target.Principal, node))
            .Commands.Select(command => command.Name).ToArray();
        Assert.Contains("gamemode", listed);
        Assert.Contains("op", listed);
    }

    private const int SplitFrame = -1;

    private static void Drain(IntentTestFixture fx)
    {
        while (fx.Transport.CapturedByEndpoint.TryDequeue(out _)) { }
    }

    private static List<int> ReadPacketIds(IntentTestFixture fx, IPEndPoint recipient)
    {
        var ids = new List<int>();
        while (fx.Transport.CapturedByEndpoint.TryDequeue(out var captured))
        {
            if (!captured.EndPoint.Equals(recipient)) continue;

            var datagram = captured.Datagram;
            if (datagram.Length < 2 || (datagram[0] & 0xf0) != (byte)BitFlags.Valid) continue;

            var frameStream = new BinaryStream(datagram[1..]);
            var frameSet = new FrameSet();
            frameSet.Decode(ref frameStream);
            frameStream.Dispose();

            foreach (var frame in frameSet.Packets)
            {
                if (frame.IsSplit())
                {
                    ids.Add(SplitFrame);
                    continue;
                }

                var gameStream = new BinaryStream(frame.Buffer.ToArray());
                if (gameStream.ReadByte() != 0xfe || gameStream.ReadByte() != PacketCompression.NONE)
                {
                    gameStream.Dispose();
                    continue;
                }

                while (!gameStream.IsEndOfFile)
                {
                    var length = gameStream.ReadUnsignedVarInt();
                    var packet = new BinaryStream(gameStream.ReadSpan(length).ToArray());
                    ids.Add(packet.ReadUnsignedVarInt());
                    packet.Dispose();
                }

                gameStream.Dispose();
            }
        }

        return ids;
    }
}
