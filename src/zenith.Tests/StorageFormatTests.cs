using System.Buffers.Binary;
using System.Text;
using Xunit;
using Zenith.Logging;
using Zenith.Player;
using Zenith.World;

namespace Zenith.Tests;

/// <summary>ADR §300: the storage format names the dimension, a 64-bit seed and a generator version, and migrates nothing it can avoid.</summary>
public sealed class StorageFormatTests
{
    private sealed class RecordingLogger : ILogger
    {
        public List<string> Warnings { get; } = [];
        public void Debug(string message) { }
        public void Info(string message) { }
        public void Warning(string message) => Warnings.Add(message);
        public void Error(string message) { }
    }

    [Fact]
    public void An_overworld_column_key_is_the_key_earlier_worlds_wrote()
    {
        // The 9-byte form of ADR §168: kind 1, then x and z big-endian with the sign bit flipped.
        Assert.Equal("017FFFFFFD80000004", Convert.ToHexString(RecordKey.Column(new ChunkCoord(-3, 4)).ToBytes()));
        Assert.Equal(RecordKey.Column(new ChunkCoord(-3, 4)), RecordKey.Column(new ChunkCoord(-3, 4), dimension: 0));
    }

    [Fact]
    public void Nether_and_End_column_keys_append_their_dimension_after_x_and_z()
    {
        var overworld = RecordKey.Column(new ChunkCoord(-3, 4)).ToBytes();
        var nether = RecordKey.Column(new ChunkCoord(-3, 4), 1).ToBytes();
        var end = RecordKey.Column(new ChunkCoord(-3, 4), 2).ToBytes();

        Assert.Equal(13, nether.Length);
        Assert.Equal(13, end.Length);
        Assert.Equal(overworld, nether[..9]);
        Assert.Equal(1u, BinaryPrimitives.ReadUInt32BigEndian(nether.AsSpan(9)));
        Assert.Equal(2u, BinaryPrimitives.ReadUInt32BigEndian(end.AsSpan(9)));
        Assert.Equal(3, new[] { overworld, nether, end }.Select(Convert.ToHexString).Distinct().Count());
    }

    [Fact]
    public void Nether_keys_still_sort_in_world_order()
    {
        var coords = new[] { (-5, 3), (-1, 0), (0, -2), (0, 0), (0, 7), (1, -9), (300, 0) };
        var keys = coords.Select(c => RecordKey.Column(new ChunkCoord(c.Item1, c.Item2), 1).ToBytes()).ToList();

        var sorted = keys.OrderBy(k => k, Comparer<byte[]>.Create((a, b) => a.AsSpan().SequenceCompareTo(b))).ToList();

        Assert.Equal(keys, sorted);
    }

    [Fact]
    public async Task A_column_of_one_dimension_is_not_read_as_another()
    {
        var storage = new InMemoryChunkStorage();
        await storage.PutColumnAsync(new ChunkCoord(1, 1), 1, [7]);

        Assert.Null(await storage.GetColumnAsync(new ChunkCoord(1, 1)));
        Assert.Null(await storage.GetColumnAsync(new ChunkCoord(1, 1), 2));
        Assert.Equal(new byte[] { 7 }, await storage.GetColumnAsync(new ChunkCoord(1, 1), 1));
    }

    [Fact]
    public async Task A_world_with_only_the_int32_identity_record_migrates_and_keeps_it()
    {
        var storage = new InMemoryChunkStorage();
        var legacy = new byte[sizeof(int) + 5];
        BinaryPrimitives.WriteInt32LittleEndian(legacy, -42);
        Encoding.UTF8.GetBytes("noise").CopyTo(legacy, sizeof(int));
        await storage.PutAsync(RecordKey.Singleton(RecordKind.WorldMetadata), legacy);
        var logger = new RecordingLogger();

        var resolved = WorldIdentity.Reconcile(storage, new WorldMetadata("noise", -42), logger);

        Assert.Equal(new WorldMetadata("noise", -42, TerrainProviders.FirstGeneratorVersion), resolved);
        Assert.Empty(logger.Warnings);
        Assert.NotNull(await storage.GetAsync(RecordKey.Singleton(RecordKind.WorldIdentity)));
        Assert.Equal(legacy, await storage.GetAsync(RecordKey.Singleton(RecordKind.WorldMetadata))); // untouched
        Assert.Equal(resolved, await storage.GetWorldMetadataAsync());
    }

    [Fact]
    public async Task A_seed_beyond_the_int32_range_round_trips()
    {
        var storage = new InMemoryChunkStorage();
        const long seed = -7_766_554_433_221_100L;

        _ = WorldIdentity.Reconcile(storage, new WorldMetadata("noise", seed), new RecordingLogger());

        Assert.Equal(new WorldMetadata("noise", seed), await storage.GetWorldMetadataAsync());
    }

    [Fact]
    public async Task A_world_keeps_its_generator_version_and_its_seed()
    {
        var storage = new InMemoryChunkStorage();
        await storage.PutWorldMetadataAsync(new WorldMetadata("noise", 5, GeneratorVersion: 7));
        var logger = new RecordingLogger();

        var resolved = WorldIdentity.Reconcile(storage, new WorldMetadata("noise", 6), logger);

        Assert.Equal(7, resolved.GeneratorVersion);
        Assert.Equal(5, resolved.Seed);
        Assert.Single(logger.Warnings); // the seed differs; the generator version is not reported
    }

    [Fact]
    public void An_unknown_generator_version_is_refused()
    {
        var error = Assert.Throws<InvalidOperationException>(() =>
            TerrainProviders.Create(TerrainProviders.ModeNoise, 1, TerrainProviders.CurrentGeneratorVersion + 1));
        Assert.Contains("generator version", error.Message);
    }

    [Fact]
    public async Task An_unreadable_identity_record_stops_the_boot_instead_of_being_replaced()
    {
        var storage = new InMemoryChunkStorage();
        var stored = new byte[] { 99, 1, 2, 3 };
        await storage.PutAsync(RecordKey.Singleton(RecordKind.WorldIdentity), stored);

        Assert.Throws<InvalidDataException>(() => WorldIdentity.Reconcile(storage, new WorldMetadata("flat", 1), new RecordingLogger()));
        Assert.Equal(stored, await storage.GetAsync(RecordKey.Singleton(RecordKind.WorldIdentity)));
    }

    [Fact]
    public void Generator_one_reads_the_low_32_bits_of_the_seed()
    {
        Assert.Equal(-42, TerrainProviders.NoiseSeed(-42));
        Assert.Equal(12345, TerrainProviders.NoiseSeed(12345));
        Assert.Equal(unchecked((int)0x1_0000_0005L), TerrainProviders.NoiseSeed(0x1_0000_0005L));
    }

    [Fact]
    public void Player_data_v4_round_trips_the_dimension()
    {
        var blob = PlayerDataBlob.Pack(1, 70, 2, 0, 0, GameMode.Survival, dimension: 1);

        Assert.Equal(PlayerDataBlob.V4ByteLength, blob.Length);
        Assert.True(PlayerDataBlob.TryUnpack(blob, out _, out var y, out _, out _, out _, out _, out _, out _, out _, out _, out _, out _,
            out var dimension));
        Assert.Equal(70, y);
        Assert.Equal(1, dimension);
    }

    [Fact]
    public void Player_data_v3_loads_in_the_overworld()
    {
        var blob = PlayerDataBlob.Pack(1, 70, 2, 0, 0, GameMode.Creative, dimension: 2)[..PlayerDataBlob.V3ByteLength];
        blob[0] = PlayerDataBlob.Version3;

        Assert.True(PlayerDataBlob.TryUnpack(blob, out _, out _, out _, out _, out _, out var mode, out _, out _, out _, out _, out _, out _,
            out var dimension));
        Assert.Equal(GameMode.Creative, mode);
        Assert.Equal(0, dimension);
    }

    [Fact]
    public void Player_data_with_an_unknown_dimension_fails_its_checks()
    {
        var blob = PlayerDataBlob.Pack(1, 70, 2, 0, 0, GameMode.Survival);
        BinaryPrimitives.WriteInt32LittleEndian(blob.AsSpan(PlayerDataBlob.V3ByteLength), 3);

        Assert.False(PlayerDataBlob.TryUnpack(blob, out _, out _, out _, out _, out _, out _, out _, out _, out _, out _, out _, out _, out _));
        Assert.Throws<ArgumentOutOfRangeException>(() => PlayerDataBlob.Pack(0, 0, 0, 0, 0, GameMode.Survival, dimension: 5));
    }
}
