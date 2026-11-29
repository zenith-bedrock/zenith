using Xunit;
using Zenith.Reference;
using Zenith.Server;

namespace Zenith.Tests;

/// <summary>
/// The captured join packets the server decodes into a model at load (ADR 185): world clocks, default game rules and the recipes
/// BDS unlocks for a new player. Every other vanilla join packet is a typed model (<see cref="JoinDataGoldenTests"/>).
/// </summary>
public class JoinStaticDataTests
{
    [Fact]
    public void The_embedded_set_was_captured_for_the_protocol_this_server_speaks()
    {
        Assert.Equal(ServerIdentity.ProtocolVersion, JoinStaticData.Protocol);
        Assert.False(string.IsNullOrEmpty(JoinStaticData.BedrockVersion));
    }

    [Theory]
    [InlineData(JoinStaticNames.WorldClocks, 2)]
    [InlineData(JoinStaticNames.GameRules, 1)]
    [InlineData(JoinStaticNames.InitialRecipes, 1)]
    public void Every_name_the_server_decodes_has_its_captured_packets(string name, int count)
    {
        var packets = JoinStaticData.Named(name).ToArray();

        Assert.Equal(count, packets.Length);
        Assert.All(packets, p => Assert.NotEmpty(p.Body));
    }

    [Fact]
    public void Only_packets_the_server_decodes_are_embedded()
    {
        string[] decoded = [JoinStaticNames.WorldClocks, JoinStaticNames.GameRules, JoinStaticNames.InitialRecipes];
        Assert.All(JoinStaticData.All, e => Assert.Contains(e.Name, decoded));
    }

    [Fact]
    public void An_unknown_name_fails_instead_of_sending_nothing()
    {
        Assert.Throws<InvalidOperationException>(() => JoinStaticData.Named("no_such_packet").ToArray());
    }
}
