using Zenith.Gameplay.Replication;
using System.Net;
using Zenith.Packets;
using Zenith.Player;
using Zenith.Raknet.Enumerator;
using Zenith.Raknet.Network;
using Zenith.Binary;
using Zenith.Session;
using Zenith.World;
using Xunit;
using Zenith.Gameplay.Survival;

namespace Zenith.Tests;

public class PlayerVisibilityJoinTests
{
    public PlayerVisibilityJoinTests() => Blocks.EnsureLoaded();

    [Fact]
    public void AnnounceJoin_sends_peer_bootstrap_even_when_pose_not_dirty()
    {
        var fx = new IntentTestFixture();
        var alice = fx.AddInGamePlayer("alice");
        alice.PositionX = 3f;
        alice.PositionY = Blocks.FlatSpawnY;
        alice.PositionZ = 4f;
        alice.Pitch = 5f;
        alice.Yaw = 90f;
        alice.HeadYaw = 90f;
        // Standing still after ADR §44 dirty-check — LastReplicated matches current pose.
        alice.Replicated.X = alice.PositionX;
        alice.Replicated.Y = alice.PositionY;
        alice.Replicated.Z = alice.PositionZ;
        alice.Replicated.Pitch = alice.Pitch;
        alice.Replicated.Yaw = alice.Yaw;
        alice.Replicated.HeadYaw = alice.HeadYaw;

        var bob = fx.AddInGamePlayer("bob");
        bob.IsInGame = false; // AnnounceJoin runs before InGame OnEnable

        while (fx.Transport.Captured.TryDequeue(out _)) { }

        PlayerVisibility.AnnounceJoin(bob, fx.Players.Online);
        foreach (var p in fx.Players.Online)
            p.Session.Transport.FlushOutgoing();

        Assert.True(fx.Transport.Captured.Count >= 1,
            "joiner must receive the PlayerList/AddPlayer bootstrap for standing peers");

        var bootstrapPacketIds = ReadUnsplitPacketIds(fx, bob.Session.RakSession().EndPoint);
        Assert.Contains((int)ProtocolInfo.ADD_PLAYER_PACKET, bootstrapPacketIds);
        Assert.DoesNotContain((int)ProtocolInfo.MOVE_ACTOR_ABSOLUTE_PACKET, bootstrapPacketIds);
        Assert.Contains((int)ProtocolInfo.UPDATE_ATTRIBUTES_PACKET, bootstrapPacketIds);
        Assert.True(bootstrapPacketIds.IndexOf((int)ProtocolInfo.UPDATE_ATTRIBUTES_PACKET) >
                    bootstrapPacketIds.IndexOf((int)ProtocolInfo.ADD_PLAYER_PACKET));
        Assert.DoesNotContain((int)ProtocolInfo.PLAYER_SKIN_PACKET, bootstrapPacketIds);
        Assert.DoesNotContain((int)ProtocolInfo.MOB_ARMOR_EQUIPMENT_PACKET, bootstrapPacketIds);

        // Standing alice still must not re-fan via MovementSystem alone.
        var system = new MovementSystem(fx.Players);
        while (fx.Transport.Captured.TryDequeue(out _)) { }
        alice.Intents.SubmitMovementInput(MovementInputState.From(
            alice.PositionX, alice.PositionY, alice.PositionZ, alice.Pitch, alice.Yaw));
        system.Tick(fx.Clock, fx.Players.Online);
        foreach (var p in fx.Players.Online)
            p.Session.Transport.FlushOutgoing();
        Assert.Empty(fx.Transport.Captured);
    }

    /// <summary>
    /// ADR §183: a peer whose connection closed in the same tick another player finishes spawning is never announced to the joiner.
    /// The departure is applied on the loop before the chunk stream announces the arrival, against the same online snapshot.
    /// </summary>
    [Fact]
    public void A_departure_in_the_same_tick_as_an_arrival_is_never_announced_to_the_joiner()
    {
        var fx = new IntentTestFixture();
        var alice = fx.AddInGamePlayer("alice");
        var bob = fx.AddInGamePlayer("bob");
        bob.IsInGame = false;

        // This tick's snapshot still holds alice: her connection closes after the loop filled it.
        var snapshot = fx.Players.Online.ToList();
        fx.Players.Remove(alice);
        fx.Players.SubmitClosedConnection(new ClosedConnection(alice, Zenith.Event.PlayerLeaveReason.Disconnected));

        new DepartureSystem(fx.Players).Tick(fx.Clock, snapshot);
        Assert.False(alice.IsInGame);

        while (fx.Transport.Captured.TryDequeue(out _)) { }
        PlayerVisibility.AnnounceJoin(bob, snapshot);
        foreach (var p in snapshot)
            p.Session.Transport.FlushOutgoing();

        Assert.DoesNotContain((int)ProtocolInfo.ADD_PLAYER_PACKET, ReadUnsplitPacketIds(fx, bob.Session.RakSession().EndPoint));
    }

    /// <summary>ADR §183: an emote is relayed by the loop, not by the receive thread, and keeps the one-per-second throttle.</summary>
    [Fact]
    public void Emotes_reach_peers_on_the_loop_with_the_throttle()
    {
        var fx = new IntentTestFixture();
        var alice = fx.AddInGamePlayer("alice");
        var bob = fx.AddInGamePlayer("bob");
        while (fx.Transport.Captured.TryDequeue(out _)) { }

        Assert.True(bob.Session.QueuePeerRelay(new EmoteRelayRequest("wave", 40, "", "")));
        Assert.True(bob.Session.QueuePeerRelay(new EmoteRelayRequest("wave", 40, "", "")));
        foreach (var p in fx.Players.Online)
            p.Session.Transport.FlushOutgoing();
        Assert.DoesNotContain((int)ProtocolInfo.EMOTE_PACKET, ReadUnsplitPacketIds(fx, alice.Session.RakSession().EndPoint));

        fx.Clock.Advance();
        new PeerRelaySystem().Tick(fx.Clock, fx.Players.Online);
        foreach (var p in fx.Players.Online)
            p.Session.Transport.FlushOutgoing();

        var received = ReadUnsplitPacketIds(fx, alice.Session.RakSession().EndPoint);
        Assert.Single(received, id => id == (int)ProtocolInfo.EMOTE_PACKET);
    }

    private static List<int> ReadUnsplitPacketIds(IntentTestFixture fx, IPEndPoint recipient)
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
                // PlayerList's skin payload may split. The packets asserted here are small and
                // therefore independently observable without testing RakNet reassembly.
                if (frame.IsSplit()) continue;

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
