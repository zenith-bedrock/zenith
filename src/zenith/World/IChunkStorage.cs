using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Text;

namespace Zenith.World;

readonly record struct ChunkCoord(int X, int Z);

/// <summary>
/// World generator identity — see <see cref="ChunkStorageExtensions.GetWorldMetadataAsync"/>. The seed is an int64 as BDS's, and the
/// generator version names the algorithm that generates the world's unedited columns (ADR §300).
/// </summary>
readonly record struct WorldMetadata(string Terrain, long Seed, int GeneratorVersion = TerrainProviders.CurrentGeneratorVersion);

/// <summary>
/// The world's storage seam (ADR §168): records addressed by <see cref="RecordKey"/>, values opaque to the store.
/// What a record means is in <see cref="ChunkStorageExtensions"/>; how it reaches the disk is in the implementation.
/// <see cref="ValueTask"/> from day one.
/// </summary>
interface IChunkStorage
{
    /// <summary>The stored bytes, or null when the record was never written.</summary>
    ValueTask<byte[]?> GetAsync(RecordKey key, CancellationToken cancellationToken = default);

    /// <summary>
    /// Write-behind: completes once the record is accepted, not when the disk has it. The array is kept by
    /// reference, so the caller must not change it afterwards.
    /// </summary>
    ValueTask PutAsync(RecordKey key, byte[] blob, CancellationToken cancellationToken = default);

    /// <summary>Await in-flight persistence. Shutdown only — never GameLoop (ADR §41).</summary>
    ValueTask FlushAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Backend operational property (ADR §114/§121), e.g. <c>"zldb.num-entries"</c>. Diagnostics only, never
    /// gameplay logic. False for an unknown name or a backend with none (never throws).
    /// </summary>
    bool TryGetProperty(string property, out string value);
}

/// <summary>What each <see cref="RecordKind"/> means, as calls the game can read.</summary>
static class ChunkStorageExtensions
{
    /// <summary>The stored blob of an overworld column, or null when it was never saved (the world then generates it).</summary>
    public static ValueTask<byte[]?> GetColumnAsync(this IChunkStorage storage, ChunkCoord coord, CancellationToken ct = default) =>
        storage.GetAsync(RecordKey.Column(coord), ct);

    /// <summary>The stored blob of a column of <paramref name="dimension"/>, or null when it was never saved (ADR §300).</summary>
    public static ValueTask<byte[]?> GetColumnAsync(this IChunkStorage storage, ChunkCoord coord, int dimension, CancellationToken ct = default) =>
        storage.GetAsync(RecordKey.Column(coord, dimension), ct);

    public static ValueTask PutColumnAsync(this IChunkStorage storage, ChunkCoord coord, byte[] blob, CancellationToken ct = default) =>
        storage.PutAsync(RecordKey.Column(coord), blob, ct);

    public static ValueTask PutColumnAsync(this IChunkStorage storage, ChunkCoord coord, int dimension, byte[] blob, CancellationToken ct = default) =>
        storage.PutAsync(RecordKey.Column(coord, dimension), blob, ct);

    public static ValueTask<byte[]?> GetInventoryAsync(this IChunkStorage storage, Guid uuid, CancellationToken ct = default) =>
        storage.GetAsync(RecordKey.Player(RecordKind.Inventory, uuid), ct);

    public static ValueTask PutInventoryAsync(this IChunkStorage storage, Guid uuid, byte[] blob, CancellationToken ct = default) =>
        storage.PutAsync(RecordKey.Player(RecordKind.Inventory, uuid), blob, ct);

    public static ValueTask<byte[]?> GetArmorAsync(this IChunkStorage storage, Guid uuid, CancellationToken ct = default) =>
        storage.GetAsync(RecordKey.Player(RecordKind.Armor, uuid), ct);

    public static ValueTask PutArmorAsync(this IChunkStorage storage, Guid uuid, byte[] blob, CancellationToken ct = default) =>
        storage.PutAsync(RecordKey.Player(RecordKind.Armor, uuid), blob, ct);

    public static ValueTask<byte[]?> GetOffhandAsync(this IChunkStorage storage, Guid uuid, CancellationToken ct = default) =>
        storage.GetAsync(RecordKey.Player(RecordKind.Offhand, uuid), ct);

    public static ValueTask PutOffhandAsync(this IChunkStorage storage, Guid uuid, byte[] blob, CancellationToken ct = default) =>
        storage.PutAsync(RecordKey.Player(RecordKind.Offhand, uuid), blob, ct);

    public static ValueTask<byte[]?> GetPlayerDataAsync(this IChunkStorage storage, Guid uuid, CancellationToken ct = default) =>
        storage.GetAsync(RecordKey.Player(RecordKind.PlayerData, uuid), ct);

    public static ValueTask PutPlayerDataAsync(this IChunkStorage storage, Guid uuid, byte[] blob, CancellationToken ct = default) =>
        storage.PutAsync(RecordKey.Player(RecordKind.PlayerData, uuid), blob, ct);

    /// <summary>The world's game rules in <see cref="GameRuleCodec"/> bytes; null until a rule is first changed.</summary>
    public static ValueTask<byte[]?> GetGameRulesAsync(this IChunkStorage storage, CancellationToken ct = default) =>
        storage.GetAsync(RecordKey.Singleton(RecordKind.GameRules), ct);

    public static ValueTask PutGameRulesAsync(this IChunkStorage storage, byte[] blob, CancellationToken ct = default) =>
        storage.PutAsync(RecordKey.Singleton(RecordKind.GameRules), blob, ct);

    /// <summary>A module's opaque state; null until the module first saves.</summary>
    public static ValueTask<byte[]?> GetModuleStateAsync(this IChunkStorage storage, string module, CancellationToken ct = default) =>
        storage.GetAsync(RecordKey.Module(module), ct);

    public static ValueTask PutModuleStateAsync(this IChunkStorage storage, string module, byte[] blob, CancellationToken ct = default) =>
        storage.PutAsync(RecordKey.Module(module), blob, ct);

    private const byte WorldIdentityFormat = 1;

    /// <summary>
    /// World identity (generator mode, seed, generator version): set once, the first time a world is opened, and never overwritten
    /// (Phase XXIV: the seed is world identity, not a per-restart config knob). Null means a brand-new world. A world that has only the
    /// first, int32 format answers from it, with generator version 1 (ADR §300); <see cref="WorldIdentity.Reconcile"/> then writes the
    /// current record beside it.
    /// </summary>
    public static async ValueTask<WorldMetadata?> GetWorldMetadataAsync(this IChunkStorage storage, CancellationToken ct = default) =>
        (await ReadWorldIdentityAsync(storage, ct).ConfigureAwait(false)).Metadata;

    /// <summary>The identity and whether it came from the first (int32) format only, so it still needs its current record.</summary>
    internal static async ValueTask<(WorldMetadata? Metadata, bool Legacy)> ReadWorldIdentityAsync(IChunkStorage storage, CancellationToken ct = default)
    {
        var current = await storage.GetAsync(RecordKey.Singleton(RecordKind.WorldIdentity), ct).ConfigureAwait(false);
        if (current is not null) return (DecodeWorldIdentity(current), false);

        var legacy = await storage.GetAsync(RecordKey.Singleton(RecordKind.WorldMetadata), ct).ConfigureAwait(false);
        if (legacy is null || legacy.Length < sizeof(int) + 1) return (null, false);
        return (new WorldMetadata(
            Encoding.UTF8.GetString(legacy.AsSpan(sizeof(int))),
            BinaryPrimitives.ReadInt32LittleEndian(legacy),
            TerrainProviders.FirstGeneratorVersion), true);
    }

    /// <summary>
    /// The current identity record: format byte, int64 seed (LE), generator version (7-bit), terrain mode (UTF-8). A record this build
    /// cannot read stops the boot: treating it as a new world would commit another identity over it.
    /// </summary>
    private static WorldMetadata DecodeWorldIdentity(byte[] bytes)
    {
        using var reader = new BinaryReader(new MemoryStream(bytes, writable: false), Encoding.UTF8);
        var format = reader.ReadByte();
        if (format != WorldIdentityFormat)
            throw new InvalidDataException($"The world identity record has format {format}; this build reads format {WorldIdentityFormat}.");
        var seed = reader.ReadInt64();
        var generatorVersion = reader.Read7BitEncodedInt();
        var terrain = Encoding.UTF8.GetString(bytes, (int)reader.BaseStream.Position, bytes.Length - (int)reader.BaseStream.Position);
        return new WorldMetadata(terrain, seed, generatorVersion);
    }

    /// <summary>Writes the current identity record. The first-format record, if the world has one, is left as it is (ADR §300).</summary>
    public static ValueTask PutWorldMetadataAsync(this IChunkStorage storage, WorldMetadata metadata, CancellationToken ct = default)
    {
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true))
        {
            writer.Write(WorldIdentityFormat);
            writer.Write(metadata.Seed);
            writer.Write7BitEncodedInt(metadata.GeneratorVersion);
            writer.Write(Encoding.UTF8.GetBytes(metadata.Terrain));
        }

        return storage.PutAsync(RecordKey.Singleton(RecordKind.WorldIdentity), stream.ToArray(), ct);
    }
}

/// <summary>Thread-safe, RAM only: the storage tests run against (ADR §39 / §60).</summary>
sealed class InMemoryChunkStorage : IChunkStorage
{
    private readonly ConcurrentDictionary<RecordKey, byte[]> _records = new();
    private int _putCount;

    /// <summary>Column puts so far — tests for ADR §45 (a column nobody edited is never written).</summary>
    public int PutCount => Volatile.Read(ref _putCount);

    public ValueTask<byte[]?> GetAsync(RecordKey key, CancellationToken cancellationToken = default)
    {
        _records.TryGetValue(key, out var blob);
        return ValueTask.FromResult<byte[]?>(blob);
    }

    public ValueTask PutAsync(RecordKey key, byte[] blob, CancellationToken cancellationToken = default)
    {
        if (key.Kind == RecordKind.Column) Interlocked.Increment(ref _putCount);
        _records[key] = blob;
        return ValueTask.CompletedTask;
    }

    /// <summary>
    /// An independent copy of what has been stored so far: what a restart after a crash would find on disk. Tests use it to boot a
    /// second world from the bytes that had already been written, and none that had not.
    /// </summary>
    public InMemoryChunkStorage Snapshot()
    {
        var copy = new InMemoryChunkStorage();
        foreach (var (key, blob) in _records) copy._records[key] = blob;
        return copy;
    }

    public ValueTask FlushAsync(CancellationToken cancellationToken = default) => ValueTask.CompletedTask;

    public bool TryGetProperty(string property, out string value)
    {
        value = "";
        return false;
    }
}
