using Xunit;
using Zenith.Gameplay.Permissions;
using Zenith.Packets;
using Zenith.Session;

namespace Zenith.Tests;

/// <summary>
/// ADR §208: a mid-game skin change is relayed at most once per <see cref="PeerRelaySystem.SkinCooldownTicks"/>, the latest change
/// waiting wins, and the trusted flag peers see is the server's decision.
/// </summary>
public sealed class SkinRelayTests
{
    private static SkinRelayRequest Skin(string id, bool claimsTrusted = false) =>
        new(new SerializedSkin { Id = id }, id, "", claimsTrusted, null, 0, 0);

    [Fact]
    public void Skin_changes_are_relayed_once_per_cooldown_and_the_latest_wins()
    {
        var fx = new IntentTestFixture();
        var player = fx.AddInGamePlayer("dresser");
        var relay = new PeerRelaySystem();

        foreach (var id in new[] { "a", "b", "c" })
            Assert.True(player.Session.QueuePeerRelay(Skin(id)));
        relay.Tick(fx.Clock, fx.Players.Online);
        Assert.Equal("c", player.Session.Skin?.Id); // one relay, of the last change

        Assert.True(player.Session.QueuePeerRelay(Skin("d")));
        Assert.True(player.Session.QueuePeerRelay(Skin("e")));
        for (ulong t = 1; t < PeerRelaySystem.SkinCooldownTicks; t++)
        {
            fx.Clock.Advance();
            relay.Tick(fx.Clock, fx.Players.Online);
            Assert.Equal("c", player.Session.Skin?.Id);
        }

        fx.Clock.Advance();
        relay.Tick(fx.Clock, fx.Players.Online);
        Assert.Equal("e", player.Session.Skin?.Id); // nothing is lost: the waiting change lands when the cooldown ends
    }

    [Fact]
    public void Only_an_authenticated_identity_gets_a_trusted_skin()
    {
        var fx = new IntentTestFixture();
        var claimant = fx.AddInGamePlayer("claimant"); // ephemeral identity
        var relay = new PeerRelaySystem();

        Assert.True(claimant.Session.QueuePeerRelay(Skin("forged", claimsTrusted: true)));
        relay.Tick(fx.Clock, fx.Players.Online);
        Assert.Equal("forged", claimant.Session.Skin?.Id);
        Assert.False(claimant.Session.SkinTrusted);

        Assert.True(PeerRelay.IsTrustedSkin(IdentityTrust.Authenticated, claimed: true));
        Assert.False(PeerRelay.IsTrustedSkin(IdentityTrust.Authenticated, claimed: false));
        Assert.False(PeerRelay.IsTrustedSkin(IdentityTrust.SelfAsserted, claimed: true));
        Assert.False(PeerRelay.IsTrustedSkin(IdentityTrust.Ephemeral, claimed: true));
    }
}
