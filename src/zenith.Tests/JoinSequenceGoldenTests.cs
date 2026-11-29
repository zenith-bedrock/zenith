using Xunit;
using Zenith.Network;
using Zenith.Packets;
using Zenith.Server;
using Zenith.Session;

namespace Zenith.Tests;

/// <summary>
/// ADR §190: a joining client is sent what a stock BDS sends, in BDS's order. A real join runs through the session host, from network
/// settings to the client saying it is initialised; the packets Zenith sent, without the additions <see cref="JoinSequence"/> declares,
/// must be BDS's capture without the omissions it declares.
/// </summary>
public sealed class JoinSequenceGoldenTests
{
    /// <summary>
    /// The packet ids BDS 1.26.63.1 sent the capture bot at join, in order (<c>bds-reference/out/join/index.json</c>, sha256
    /// 440f78afdcee57c63af0cfd8a2b63bf78f36cc27b79ef789d3586292b3823dfd; the capture is not copied into the repository).
    /// </summary>
    private static readonly int[] BdsJoin =
    [
        143, 3, 2, 6, 124, 63, 344, 313, 337, 11, 165, 165, 165, 165, 165, 165, 165, 165, 165, 165, 165, 165, 165, 162, 43, 344, 60, 59,
        188, 187, 72, 63, 187, 122, 119, 160, 198, 320, 338, 145, 302, 49, 49, 49, 49, 48, 52, 76, 45, 45, 314, 70, 45, 42, 2, 314, 199, 314,
    ];

    private static LoginPacket SelfSignedLogin(string name)
    {
        static string B64Url(string s) =>
            Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(s)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        static string Jwt(string payload) => $"{B64Url("{}")}.{B64Url(payload)}.sig";
        return new LoginPacket
        {
            Protocol = ServerIdentity.ProtocolVersion,
            AuthInfo = new LoginPacket.AuthenticationInfo
            {
                AuthenticationType = LoginPacket.AuthenticationInfo.TypeSelfSigned,
                Token = Jwt("{\"xname\":\"" + name + "\"}")
            },
            ClientDataJwt = Jwt("{\"ThirdPartyName\":\"" + name + "\"}")
        };
    }

    private static bool IsPlayerSpawn(ReceivedPacket packet) =>
        packet.Id == (int)ProtocolInfo.PLAY_STATUS_PACKET &&
        System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(packet.Body) == PlayStatusPacket.PlayerSpawn;

    /// <summary>Every packet a client receives from first contact until it is in the world, in order.</summary>
    private static async Task<List<ReceivedPacket>> JoinAsync(string name)
    {
        var fx = new IntentTestFixture();
        fx.Context.Config.Auth.NormalizeAndValidate();
        var client = new ProbeConnection(new GameSessionHost(fx.Context), name);
        var received = new List<ReceivedPacket>();
        var join = new JoinSystem();
        var streaming = new ChunkStreamSystem(fx.World);

        client.Send(new RequestNetworkSettingsPacket { ProtocolVersion = ServerIdentity.ProtocolVersion });
        received.AddRange(client.Drain());
        client.Send(SelfSignedLogin(name));
        received.AddRange(client.Drain());
        client.Send(ClientPacket.ResourcePackResponse(ResourcePackClientResponsePacket.STATUS_HAVE_ALL_PACKS));
        received.AddRange(client.Drain());
        client.Send(ClientPacket.ResourcePackResponse(ResourcePackClientResponsePacket.STATUS_COMPLETED));
        received.AddRange(client.Drain());
        join.Tick(fx.Clock, fx.Players.Online);
        received.AddRange(client.Drain());
        client.Send(new RequestChunkRadiusPacket { Radius = 2, MaxRadius = 2 });
        received.AddRange(client.Drain());

        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (!received.Any(IsPlayerSpawn) && DateTime.UtcNow < deadline)
        {
            fx.Clock.AdvanceBy(1);
            join.Tick(fx.Clock, fx.Players.Online);
            streaming.Tick(fx.Clock, fx.Players.Online);
            received.AddRange(client.Drain());
            await Task.Delay(5);
        }
        Assert.Contains(received, IsPlayerSpawn);

        var player = fx.Players.Get(name)!;
        client.Send(new SetLocalPlayerAsInitializedPacket { ActorRuntimeId = (ulong)player.RuntimeId });
        join.Tick(fx.Clock, fx.Players.Online);
        received.AddRange(client.Drain());
        Assert.True(player.IsInGame);
        Assert.False(client.IsClosed);
        return received;
    }

    private static List<int> Expected()
    {
        var expected = new List<int>();
        var seen = new HashSet<int>();
        foreach (var id in BdsJoin)
        {
            if (JoinSequence.NotSentByZenith.Contains(id)) continue;
            if (JoinSequence.RepeatedOnlyByBds.Contains(id) && !seen.Add(id)) continue;
            expected.Add(id);
        }
        return expected;
    }

    [Fact]
    public async Task A_join_sends_what_BDS_sends_in_BDS_order()
    {
        var received = await JoinAsync("Golden");
        var sent = received.Select(p => p.Id).Where(id => !JoinSequence.SentOnlyByZenith.Contains(id)).ToList();

        var expected = Expected();
        Assert.True(expected.SequenceEqual(sent),
            $"expected {string.Join(", ", expected)}{Environment.NewLine}     sent {string.Join(", ", sent)}");
    }

    [Fact]
    public async Task What_Zenith_adds_is_not_a_BDS_packet_and_what_it_omits_never_slips_in()
    {
        var received = await JoinAsync("Declared");
        var bds = BdsJoin.ToHashSet();
        Assert.All(JoinSequence.SentOnlyByZenith, id => Assert.DoesNotContain(id, bds));
        Assert.All(JoinSequence.NotSentByZenith, id => Assert.Contains(id, bds));
        Assert.DoesNotContain(received, p => JoinSequence.NotSentByZenith.Contains(p.Id));
    }

    [Fact]
    public void The_bytes_encoded_at_boot_are_what_a_fresh_encoding_gives()
    {
        var fx = new IntentTestFixture();
        var context = fx.Context;
        var join = context.JoinPackets;
        Assert.Equal(Zenith.Protocol.ItemRegistryBuilder.Build(context.ItemPalette).Encode().ToArray(), join.ItemRegistry.Bytes.ToArray());
        Assert.Equal(Zenith.Protocol.CreativeContentBuilder.Build(context.Creative, context.ItemPalette).Encode().ToArray(), join.CreativeContent.Bytes.ToArray());
        Assert.Equal(Zenith.Protocol.CraftingDataBuilder.Build(context.Recipes, context.ItemPalette, context.Brewing).Encode().ToArray(), join.CraftingData.Bytes.ToArray());
        Assert.Equal(context.JoinData.BiomeDefinitions.Encode().ToArray(), join.BiomeDefinitions.Bytes.ToArray());
        Assert.Equal(context.JoinData.EntityProperties.Length, join.EntityProperties.Length);
    }
}
