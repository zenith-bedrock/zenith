using Xunit;
using Zenith.Gameplay.Permissions;
using Zenith.Network;
using Zenith.Packets;
using Zenith.Player;
using Zenith.Server;
using Zenith.World;

namespace Zenith.Tests;

/// <summary>
/// ADR §204: an asserted identity (self-signed, offline) keeps its data in a namespace of its own, so claiming a verified player's
/// UUID reaches none of their data. Names and UUIDs are unique online, and only the same verified account displaces a session.
/// </summary>
public sealed class IdentityNamespaceTests
{
    public IdentityNamespaceTests() => Blocks.EnsureLoaded();

    [Fact]
    public void A_verified_identity_stores_under_its_UUID_and_an_asserted_one_under_a_separate_id()
    {
        var uuid = Guid.NewGuid();
        Assert.Equal(uuid, PlayerStorageId.For(uuid, IdentityTrust.Authenticated));
        var asserted = PlayerStorageId.For(uuid, IdentityTrust.SelfAsserted);
        Assert.NotEqual(uuid, asserted);
        Assert.Equal(asserted, PlayerStorageId.SelfAsserted(uuid)); // fixed: part of the world format
        Assert.Equal(8, asserted.Version);
    }

    [Fact]
    public void A_self_signed_login_claiming_a_verified_players_UUID_does_not_reach_their_inventory()
    {
        var fx = new IntentTestFixture();
        var victimUuid = Guid.NewGuid();
        var victim = new Player.Player("victim", null!, 1, victimUuid, trust: IdentityTrust.Authenticated, level: fx.World);
        Assert.True(victim.Inventory.TrySet(0, StackId.FromItem(fx.Context.ItemPalette.Require("minecraft:diamond")), 64));
        fx.World.Persistence.PersistInventory(victim);

        var impostor = new Player.Player("impostor", null!, 2, victimUuid, trust: IdentityTrust.SelfAsserted, level: fx.World);
        Assert.False(fx.World.Persistence.TryLoadInventory(impostor)); // nothing under the asserted namespace
        Assert.NotEqual(victim.Inventory.Get(0), impostor.Inventory.Get(0)); // the starter bag, not the victim's diamonds

        var again = new Player.Player("victim", null!, 3, victimUuid, trust: IdentityTrust.Authenticated, level: fx.World);
        Assert.True(fx.World.Persistence.TryLoadInventory(again)); // the verified owner still finds it
        Assert.Equal(64, again.Inventory.Get(0).Count);
    }

    [Fact]
    public void Names_are_unique_in_any_case_and_a_UUID_is_online_once()
    {
        var players = new PlayerManager();
        var uuid = Guid.NewGuid();
        var alice = new Player.Player("Alice", null!, 1, uuid);
        Assert.True(players.TryAdd(alice));
        Assert.False(players.TryAdd(new Player.Player("ALICE", null!, 2, Guid.NewGuid())));
        Assert.False(players.TryAdd(new Player.Player("Mallory", null!, 3, uuid)));
        Assert.Single(players.Online);

        players.Remove(new Player.Player("alice", null!, 4, uuid)); // not the online instance: nothing is removed
        Assert.Same(alice, players.Get("alice"));
        players.Remove(alice);
        Assert.Empty(players.Online);
    }

    [Fact]
    public void A_self_signed_login_with_an_online_name_is_rejected_and_does_not_kick_the_player()
    {
        var fx = new IntentTestFixture();
        var host = new GameSessionHost(fx.Context);
        var first = new ProbeConnection(host, "first");
        first.Send(new RequestNetworkSettingsPacket { ProtocolVersion = ServerIdentity.ProtocolVersion });
        first.Drain();
        first.Send(ClientJourneyTests.SelfSignedLogin("Steve"));
        first.Drain();
        var online = Assert.Single(fx.Players.Online);

        var second = new ProbeConnection(host, "second");
        second.Send(new RequestNetworkSettingsPacket { ProtocolVersion = ServerIdentity.ProtocolVersion });
        second.Drain();
        second.Send(ClientJourneyTests.SelfSignedLogin("steve"));
        second.Drain();

        Assert.Same(online, Assert.Single(fx.Players.Online));
        Assert.False(first.IsClosed, "the online player was kicked by an asserted login");
        Assert.True(second.IsClosed);
    }

    [Theory]
    [InlineData("Steve", true)]
    [InlineData("Some Player_42", true)]
    [InlineData("", false)]
    [InlineData(" Steve", false)]
    [InlineData("Ste\nve", false)]
    [InlineData("§cRed", false)]
    [InlineData("A23456789012345678901234567890123", false)] // 33 characters
    public void Asserted_names_are_validated(string name, bool valid) =>
        Assert.Equal(valid, PlayerNames.IsValidSelfAsserted(name));
}
