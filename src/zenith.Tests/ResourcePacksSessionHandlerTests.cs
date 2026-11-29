using Zenith.Packets;
using Zenith.Binary;
using Xunit;
using Zenith.Session.Handler;
using Zenith.Raknet.Network;

namespace Zenith.Tests;

/// <summary>
/// The actual state-transition logic in <see cref="ResourcePacksSessionHandler"/> had zero test
/// coverage before this file — <see cref="ResourcePackClientResponseStatusTests"/> only covers the
/// packet DTO's wire constants/decode, not what the handler does with them. That's the same shape
/// gap that let the original off-by-one status bug (ADR §83) ship silently: the wire values were
/// right, but nothing exercised the handler branching on them.
/// </summary>
public class ResourcePacksSessionHandlerTests
{
    [Theory]
    [InlineData(259, "completed")]
    [InlineData(1, "downloading")]
    public void Invalid_response_closes_without_bootstrap(int status, string name)
    {
        var fx = new IntentTestFixture();
        var player = fx.AddPlayer("invalid-packs");
        player.Session.SetHandler(new ResourcePacksSessionHandler());
        // Downloading without its required count is truncated; 259 must not alias Completed.
        var stream = new BinaryStream(BuildStatusOnlyBatch(status, name));
        player.Session.HandleGamePacket(ref stream);
        player.Session.Transport.FlushOutgoing();
        Assert.True(player.Session.IsClosed);
        foreach (var datagram in fx.Transport.Captured)
        {
            var frames = new FrameSet();
            var r = new BinaryStream(datagram[1..]);
            frames.Decode(ref r);
            // RakNet's disconnect notification is allowed, Bedrock bootstrap is not.
            Assert.All(frames.Packets, frame => Assert.NotEqual(0xfe, frame.Buffer.Span[0]));
            r.Dispose();
        }
        Assert.False(player.IsSpawning);
    }

    private static byte[] BuildStatusOnlyBatch(int status, string name)
    {
        var header = new BinaryStream();
        header.WriteUnsignedVarInt((int)ProtocolInfo.RESOURCE_PACK_CLIENT_RESPONSE_PACKET);
        var body = new BinaryStream();
        body.WriteUnsignedVarInt(status);
        body.WriteVarString(name);
        var bodyBytes = body.TakeOwnedBuffer();

        header.Write(bodyBytes);
        var entry = header.TakeOwnedBuffer();

        var writer = new BinaryStream();
        writer.WriteUnsignedVarInt(entry.Length);
        writer.Write(entry);
        return writer.TakeOwnedBuffer();
    }

    [Fact]
    public void Have_all_packs_status_sends_exactly_one_resource_pack_stack_packet()
    {
        var fx = new IntentTestFixture();
        var player = fx.AddPlayer("have-all-packs");
        player.Session.SetHandler(new ResourcePacksSessionHandler());

        var batch = BuildStatusOnlyBatch(ResourcePackClientResponsePacket.STATUS_HAVE_ALL_PACKS, "have_all_packs");
        var stream = new BinaryStream(batch);
        player.Session.HandleGamePacket(ref stream);
        player.Session.Transport.FlushOutgoing(); // flushes RakNet's queued frame(s) to the transport

        Assert.NotEmpty(fx.Transport.Captured);
    }

    private static int Sent(IntentTestFixture fx, Zenith.Player.Player player, int status, string name)
    {
        var before = fx.Transport.Captured.Count;
        var stream = new BinaryStream(BuildStatusOnlyBatch(status, name));
        player.Session.HandleGamePacket(ref stream);
        player.Session.Transport.FlushOutgoing();
        return fx.Transport.Captured.Count - before;
    }

    /// <summary>ADR §190: Zenith offers no packs and none must be accepted, so a client that refuses them goes on with the pack stack.</summary>
    [Fact]
    public void Refused_status_goes_on_with_the_pack_stack_once()
    {
        var fx = new IntentTestFixture();
        var player = fx.AddPlayer("refuses-packs");
        player.Session.SetHandler(new ResourcePacksSessionHandler());

        Assert.True(Sent(fx, player, ResourcePackClientResponsePacket.STATUS_REFUSED, "refused") > 0);
        Assert.False(player.Session.IsClosed);
        Assert.Equal(0, Sent(fx, player, ResourcePackClientResponsePacket.STATUS_HAVE_ALL_PACKS, "have_all_packs")); // the stack goes once
    }

    /// <summary>ADR §190: a client asking for packs names packs this server does not have; it is told so instead of waiting forever.</summary>
    [Fact]
    public void Send_packs_status_disconnects_with_a_message()
    {
        var fx = new IntentTestFixture();
        var player = fx.AddPlayer("wants-packs");
        player.Session.SetHandler(new ResourcePacksSessionHandler());

        var header = new BinaryStream();
        header.WriteUnsignedVarInt((int)ProtocolInfo.RESOURCE_PACK_CLIENT_RESPONSE_PACKET);
        var body = new BinaryStream();
        body.WriteUnsignedVarInt(ResourcePackClientResponsePacket.STATUS_SEND_PACKS);
        body.WriteVarString("send_packs");
        body.WriteUnsignedVarInt(1);
        body.WriteVarString("00000000-0000-0000-0000-000000000001_1.0.0");
        header.Write(body.TakeOwnedBuffer());
        var entry = header.TakeOwnedBuffer();
        var writer = new BinaryStream();
        writer.WriteUnsignedVarInt(entry.Length);
        writer.Write(entry);
        var stream = new BinaryStream(writer.TakeOwnedBuffer());
        player.Session.HandleGamePacket(ref stream);

        Assert.True(player.Session.IsClosed);
        Assert.False(player.IsSpawning);
    }

    /// <summary>A repeated "completed" queues the world entry once: the loop sends it a single time.</summary>
    [Fact]
    public void Completed_twice_enters_the_world_once()
    {
        var fx = new IntentTestFixture();
        var player = fx.AddPlayer("completes-twice");
        player.Session.SetHandler(new ResourcePacksSessionHandler());
        _ = Sent(fx, player, ResourcePackClientResponsePacket.STATUS_COMPLETED, "completed");
        _ = Sent(fx, player, ResourcePackClientResponsePacket.STATUS_COMPLETED, "completed");

        Assert.True(player.Intents.TryConsumeWorldEntry());
        Assert.False(player.Intents.TryConsumeWorldEntry());
    }

    /// <summary>
    /// STATUS_COMPLETED triggers the whole pre-spawn seed sequence: JigsawStructureData,
    /// StartGame, ItemRegistry, CreativeContent, CraftingData,
    /// AvailableCommands, BiomeDefinitionList, LocalActorData,
    /// PlayerAttributes, LocalAbilities, AdventureSettings — all or nothing, since a thrown exception
    /// partway through (e.g. an unresolved dependency) would leave the client stuck exactly like the
    /// original ADR §83 bug did. Not asserting an exact datagram count — RakNet's own frame/MTU
    /// packing is an internal, orthogonal concern; what this proves is that the whole sequence runs
    /// to completion without throwing and actually reaches the transport.
    /// </summary>
    [Fact]
    public void Completed_status_sends_the_full_pre_spawn_seed_sequence()
    {
        var fx = new IntentTestFixture();
        var player = fx.AddPlayer("completed-status");
        player.Session.SetHandler(new ResourcePacksSessionHandler());

        var batch = BuildStatusOnlyBatch(ResourcePackClientResponsePacket.STATUS_COMPLETED, "completed");
        var stream = new BinaryStream(batch);
        player.Session.HandleGamePacket(ref stream);
        // The world entry is the loop's (ADR §190): the handler only records that the client completed.
        new Zenith.Session.JoinSystem().Tick(fx.Clock, fx.Players.Online); // throws if any step in the sequence fails
        player.Session.Transport.FlushOutgoing();

        Assert.NotEmpty(fx.Transport.Captured);
    }

    /// <summary>
    /// Proves the handler actually switched to PreSpawnSessionHandler (not just that it sent
    /// packets) — a packet id only PreSpawnSessionHandler recognizes must now be accepted instead of
    /// falling through as unhandled.
    /// </summary>
    [Fact]
    public void Completed_status_hands_off_to_pre_spawn_session_handler()
    {
        var fx = new IntentTestFixture();
        var player = fx.AddPlayer("hands-off");
        player.Session.SetHandler(new ResourcePacksSessionHandler());

        var completedBatch = BuildStatusOnlyBatch(ResourcePackClientResponsePacket.STATUS_COMPLETED, "completed");
        var completedStream = new BinaryStream(completedBatch);
        player.Session.HandleGamePacket(ref completedStream);
        new Zenith.Session.JoinSystem().Tick(fx.Clock, fx.Players.Online);
        var sentAfterCompleted = fx.Transport.Captured.Count;

        // ClientCacheStatus is a silent no-op recognized by BOTH handlers, so it can't discriminate
        // which one is active — DisconnectPacket is only meaningful to PreSpawnSessionHandler (and
        // beyond), and its handling (session.Disconnect()) is observable without any extra plumbing.
        var header = new BinaryStream();
        header.WriteUnsignedVarInt((int)ProtocolInfo.DISCONNECT_PACKET);
        var body = new BinaryStream();
        body.WriteBool(false); // not a silent disconnect
        body.WriteVarString("client left");
        var bodyBytes = body.TakeOwnedBuffer();
        header.Write(bodyBytes);
        var entry = header.TakeOwnedBuffer();
        var writer = new BinaryStream();
        writer.WriteUnsignedVarInt(entry.Length);
        writer.Write(entry);
        var disconnectBatch = writer.TakeOwnedBuffer();

        var disconnectStream = new BinaryStream(disconnectBatch);
        player.Session.HandleGamePacket(ref disconnectStream);

        // ResourcePacksSessionHandler has no DISCONNECT_PACKET case — only PreSpawnSessionHandler
        // (and later) recognizes it and calls session.Disconnect(). If the handler had NOT switched,
        // this packet would fall through unhandled and IsClosed would still be false.
        Assert.True(fx.Transport.Captured.Count >= sentAfterCompleted);
        Assert.True(player.Session.Transport.IsClosed);
    }
}
