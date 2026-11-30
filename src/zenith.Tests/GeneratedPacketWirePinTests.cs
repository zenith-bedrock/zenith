using Xunit;
using Zenith.Binary;
using Zenith.Packets;

namespace Zenith.Tests;

/// <summary>
/// Six hand-written packets moved onto the [GamePacket] generator (phase 8b). The expected bytes were recorded from the hand-written
/// encoders before the move, so the move changed nothing on the wire; the generated decoders read the same bytes back.
/// </summary>
public class GeneratedPacketWirePinTests
{
    public static TheoryData<string, string> Pins => new()
    {
        { "SetActorMotion", "28070000003F0000A0BF000040402A" },
        { "SetActorLink", "29120901010000000000" },
        { "NetworkChunkPublisherUpdate", "79C7018001F403A00100000000" },
        { "ResourcePackStack", "07010007312E32362E3632000000000001" },
        { "ResourcePacksInfo", "06000100010000000000000000000000000000000005312E302E3000" },
        { "LevelChunk", "3A050E000500000004010203FA00" },
    };

    private static DataPacket Sample(string name) => name switch
    {
        "SetActorMotion" => new SetActorMotionPacket { ActorRuntimeId = 7, VelocityX = 0.5f, VelocityY = -1.25f, VelocityZ = 3f, Tick = 42 },
        "SetActorLink" => new SetActorLinkPacket { RiderUniqueId = -5, RiddenUniqueId = 9, LinkType = SetActorLinkPacket.TypeRider, Immediate = true, CausedByRider = false },
        "NetworkChunkPublisherUpdate" => new NetworkChunkPublisherUpdatePacket { BlockX = -100, BlockY = 64, BlockZ = 250, Radius = 160 },
        "ResourcePackStack" => new ResourcePackStackPacket { MustAccept = true, GameVersion = "1.26.62", ExperimentsPreviouslyToggled = false, HasEditorPacks = true },
        "ResourcePacksInfo" => new ResourcePacksInfoPacket { MustAccept = false, HasAddons = true, HasScripts = false, ForceDisableVibrantVisuals = true, WorldTemplateVersion = "1.0.0" },
        "LevelChunk" => new LevelChunkPacket { ChunkX = -3, ChunkZ = 7, DimensionId = 0, SubChunkCount = 5, ExtraPayload = [1, 2, 3, 250] },
        _ => throw new ArgumentOutOfRangeException(nameof(name)),
    };

    private static DataPacket Empty(string name) => name switch
    {
        "SetActorMotion" => new SetActorMotionPacket(),
        "SetActorLink" => new SetActorLinkPacket(),
        "NetworkChunkPublisherUpdate" => new NetworkChunkPublisherUpdatePacket(),
        "ResourcePackStack" => new ResourcePackStackPacket(),
        "ResourcePacksInfo" => new ResourcePacksInfoPacket(),
        "LevelChunk" => new LevelChunkPacket(),
        _ => throw new ArgumentOutOfRangeException(nameof(name)),
    };

    [Theory]
    [MemberData(nameof(Pins))]
    public void The_generated_encoding_is_the_hand_written_one(string name, string hex) =>
        Assert.Equal(hex, Convert.ToHexString(((IEncodable)Sample(name)).Encode()));

    [Theory]
    [MemberData(nameof(Pins))]
    public void The_generated_decoder_reads_it_back(string name, string hex)
    {
        var bytes = Convert.FromHexString(hex);
        var stream = new BinaryStream(bytes);
        Assert.Equal(Sample(name).Id, stream.ReadUnsignedVarInt());
        var decoded = Empty(name);
        ((IDecodable)decoded).Decode(ref stream);
        Assert.Equal(bytes.Length, stream.Offset);
        Assert.Equal(hex, Convert.ToHexString(((IEncodable)decoded).Encode()));
    }

    [Fact]
    public void Non_empty_lists_round_trip()
    {
        var stack = new ResourcePackStackPacket
        {
            GameVersion = "1.26.62",
            Packs = [new StackPackEntry("pack", "1.0.0", "")],
            Experiments = [new ExperimentEntry("data_driven_items", true)],
        };
        var publisher = new NetworkChunkPublisherUpdatePacket { Radius = 32, SavedChunks = [new SavedChunk(-2, 3)] };
        var chunk = new LevelChunkPacket { SubChunkRequestLimit = 4, CacheEnabled = true, BlobIds = [new ChunkBlobId(0xDEADBEEFCAFEUL)] };

        foreach (var (packet, empty) in new (DataPacket, DataPacket)[]
                 {
                     (stack, new ResourcePackStackPacket()), (publisher, new NetworkChunkPublisherUpdatePacket()), (chunk, new LevelChunkPacket()),
                 })
        {
            var bytes = ((IEncodable)packet).Encode().ToArray();
            var stream = new BinaryStream(bytes);
            stream.ReadUnsignedVarInt();
            ((IDecodable)empty).Decode(ref stream);
            Assert.Equal(bytes.Length, stream.Offset);
            Assert.Equal(bytes, ((IEncodable)empty).Encode().ToArray());
        }
    }
}
