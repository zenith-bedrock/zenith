using System.IO.Compression;
using Xunit;
using Zenith.Nbt;
using Zenith.Packets;
using Zenith.Protocol;
using Zenith.World;

namespace Zenith.Tests;

public class SpawnPathWireTests
{
    private static readonly JoinData Join = JoinData.LoadEmbedded();

    /// <summary>The 2225 biome list BDS sends: 89 biomes, tags but no chunk-generation data, every index inside the string table.</summary>
    [Fact]
    public void Captured_biomes_index_their_string_table()
    {
        var biomes = Join.BiomeDefinitions;
        Assert.Equal(89, biomes.Biomes.Length);
        Assert.Equal(187, biomes.Strings.Length);
        var references = biomes.Biomes.SelectMany(b => (b.Tags ?? []).Append(b.NameIndex));
        Assert.All(references, index => Assert.InRange((int)index, 0, biomes.Strings.Length - 1));
    }

    [Fact]
    public void Biome_definition_list_is_packet_0x7a_with_89_definitions()
    {
        var bytes = Join.BiomeDefinitions.Encode().ToArray();
        Assert.Equal(0x7a, bytes[0]);
        Assert.Equal(0x59, bytes[1]);
    }

    [Fact]
    public void Jigsaw_structure_data_encodes_the_vanilla_network_nbt_compound()
    {
        var bytes = Join.JigsawStructures.Encode().ToArray();
        var stream = new Zenith.Binary.BinaryStream(bytes);
        Assert.Equal(313, (int)stream.ReadUnsignedVarInt());

        var decoded = NbtCodec.Decode(
            stream.Buffer.AsSpan(stream.Offset, stream.Length - stream.Offset), NbtEncoding.Network);
        Assert.Equal(stream.Length - stream.Offset, decoded.BytesConsumed);
        Assert.Equal(string.Empty, decoded.Root.Name);
        Assert.True(decoded.Root.Tag.TryGetCompound(out var rules));
        Assert.True(rules.TryGet("jigsaws", out var jigsawRulesTag));
        Assert.True(jigsawRulesTag.TryGetList(out var jigsawRules));
        Assert.Equal(NbtType.Compound, jigsawRules.ElementType);
        Assert.True(jigsawRules.Count > 0);
    }

    [Fact]
    public void GamePacket_under_threshold_uses_compression_none()
    {
        var gp = new GamePacket
        {
            Compression = PacketCompression.ZLIB,
            CompressionThreshold = 256,
            Packets = [new PlayStatusPacket { Status = 0 }]
        };
        var wire = gp.Encode().ToArray();
        Assert.Equal(0xfe, wire[0]); // MessageIdentifier.Game
        Assert.Equal(PacketCompression.NONE, wire[1]);
    }

    [Fact]
    public void GamePacket_over_threshold_uses_zlib_flate()
    {
        var big = new byte[400];
        // Build via LevelChunk with large payload
        var gp = new GamePacket
        {
            Compression = PacketCompression.ZLIB,
            CompressionThreshold = 256,
            Packets =
            [
                new LevelChunkPacket
                {
                    ChunkX = 0,
                    ChunkZ = 0,
                    SubChunkCount = 1,
                    ExtraPayload = big
                }
            ]
        };
        var wire = gp.Encode().ToArray();
        Assert.Equal(0xfe, wire[0]);
        Assert.Equal(PacketCompression.ZLIB, wire[1]);

        // Must be raw deflate-decompressible (algorithm 0xff framing under threshold).
        using var ms = new MemoryStream(wire, 2, wire.Length - 2);
        using var inflate = new DeflateStream(ms, CompressionMode.Decompress);
        using var outMs = new MemoryStream();
        inflate.CopyTo(outMs);
        Assert.True(outMs.Length > 0);
    }

    [Fact]
    public void Level_chunk_batch_size_is_one_per_envelope()
    {
        // Noise columns are large — one LevelChunk per GamePacket (ADR §14 adendo).
        Assert.Equal(1, WorldProtocol.LevelChunkBatchSize);
    }

    [Fact]
    public void Default_spawn_ready_radius_is_smaller_than_default_view()
    {
        // ADR §70: leave loading with a small ready-disk; ChunkStream fills the rest.
        var config = new Zenith.Server.ServerConfig();
        Assert.Equal(2, config.World.SpawnReadyRadius);
        Assert.Equal(4, config.World.SpawnChunkRadius);
        Assert.True(config.World.SpawnReadyRadius <= config.World.SpawnChunkRadius);
    }

    [Fact]
    public void StartGame_eye_height_offset_constant()
    {
        Assert.Equal(1.62f, Blocks.PlayerEyeHeight);
        Assert.Equal(-60, Blocks.FlatSpawnY);
    }
}
