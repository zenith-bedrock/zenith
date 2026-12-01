using Zenith.Binary;

namespace Zenith.World;

/// <summary>
/// One 16×16 column of the world, owned by <see cref="World"/> while it is resident (ADR §167): one section per 16 blocks of
/// its dimension's <see cref="Height"/> (ADR §301), a biome, and the <see cref="BlockEntity"/> of every cell that has one. It is born complete —
/// generated from terrain or decoded from storage — and published once; afterwards only the GameLoop writes it.
/// <para/>
/// What a client receives (<see cref="GetWire"/>) is serialised from the live sections, so a late joiner sees every edit
/// without a replay of block updates. The bytes are cached per edit version.
/// </summary>
sealed class WorldColumn
{
    private const int BiomeNetworkBorderBlocksEmpty = 0;
    private const byte BiomePaletteHeader = 1;

    private readonly Section?[] _sections;

    // The liquid layer (Bedrock's block layer 1, ADR §189): water held inside the block of the main layer. Sparse: a section exists only
    // once one of its cells has held something there.
    private readonly Section?[] _liquid;
    private readonly Dictionary<int, BlockEntity> _entities = new();
    private readonly Lock _wireGate = new();
    private int _editVersion;
    private int _wireVersion = -1;
    private WirePayload _wire;
    private volatile bool _dirty;

    public WorldColumn(ChunkCoord coord, int dimensionId, int biomeNetworkId)
    {
        Coord = coord;
        DimensionId = dimensionId;
        BiomeNetworkId = biomeNetworkId;
        Height = DimensionHeight.Of(dimensionId);
        _sections = new Section?[Height.SectionCount];
        _liquid = new Section?[Height.SectionCount];
    }

    public ChunkCoord Coord { get; }
    public int DimensionId { get; }
    public int BiomeNetworkId { get; }

    /// <summary>The vertical range of this column: its dimension's (ADR §301).</summary>
    public DimensionHeight Height { get; }

    /// <summary>How many section slots the column has (its dimension's height in sections).</summary>
    public int SectionCount => _sections.Length;

    /// <summary>Edited since it was generated or loaded, so storage no longer matches it.</summary>
    public bool IsDirty => _dirty;

    /// <summary>Bumped by every block edit; a client that was sent version N is stale once this is not N.</summary>
    public int EditVersion => Volatile.Read(ref _editVersion);

    public void MarkDirty() => _dirty = true;

    public void ClearDirty() => _dirty = false;

    /// <summary>
    /// One bit per section that has cells taking random ticks. A column with no bit set is asleep: the tick system
    /// skips it without looking (ADR §169). Kept by <see cref="Set"/> and <see cref="SetSection"/>.
    /// </summary>
    public int RandomTickMask => _randomTickMask;

    private int _randomTickMask;

    private void RefreshTickBit(int index)
    {
        if (_sections[index] is { RandomTickableCount: > 0 }) _randomTickMask |= 1 << index;
        else _randomTickMask &= ~(1 << index);
    }

    public Section? SectionAt(int index) => (uint)index < (uint)_sections.Length ? _sections[index] : null;

    public Section? SectionAt(int index, BlockLayer layer) =>
        (uint)index >= (uint)_sections.Length ? null : layer == BlockLayer.Main ? _sections[index] : _liquid[index];

    /// <summary>Install a section while the column is still being built (generation, decode) — never on a published column.</summary>
    public void SetSection(int index, Section section)
    {
        _sections[index] = section;
        RefreshTickBit(index);
    }

    /// <summary>As <see cref="SetSection(int, Section)"/>, for either layer. The liquid layer never random-ticks.</summary>
    public void SetSection(int index, Section section, BlockLayer layer)
    {
        if (layer == BlockLayer.Main) SetSection(index, section);
        else _liquid[index] = section;
    }

    /// <summary>Whether any cell of the column holds something in its liquid layer.</summary>
    public bool HasLiquidLayer
    {
        get
        {
            foreach (var section in _liquid)
                if (section is { IsAllAir: false }) return true;
            return false;
        }
    }

    public bool InRange(int y) => Height.Contains(y);

    public int Get(int x, int y, int z) => Get(x, y, z, BlockLayer.Main);

    public int Get(int x, int y, int z, BlockLayer layer)
    {
        if (!InRange(y)) return Blocks.Air;
        var section = (layer == BlockLayer.Main ? _sections : _liquid)[Height.SectionIndexOf(y)];
        return section is null ? Blocks.Air : section.Get(ChunkMath.ToLocal(x), ChunkMath.ToLocal(y), ChunkMath.ToLocal(z));
    }

    /// <summary>Owner-thread write; false when out of range or already that block.</summary>
    public bool Set(int x, int y, int z, int runtimeId) => Set(x, y, z, runtimeId, BlockLayer.Main);

    /// <summary>Owner-thread write to either layer; false when out of range or already that block.</summary>
    public bool Set(int x, int y, int z, int runtimeId, BlockLayer layer)
    {
        if (!InRange(y)) return false;
        var index = Height.SectionIndexOf(y);
        var sections = layer == BlockLayer.Main ? _sections : _liquid;
        var section = sections[index];
        if (section is null)
        {
            if (runtimeId == Blocks.Air) return false;
            section = Section.Uniform(Blocks.Air);
            sections[index] = section;
        }

        if (!section.Set(Section.IndexOf(ChunkMath.ToLocal(x), ChunkMath.ToLocal(y), ChunkMath.ToLocal(z)), runtimeId)) return false;
        if (layer == BlockLayer.Main) RefreshTickBit(index);
        _dirty = true;
        Interlocked.Increment(ref _editVersion); // after the section changed — see GetWire
        return true;
    }

    // ---- block entities (owner thread only) ----

    public int EntityCount => _entities.Count;

    /// <summary>Y above the floor, then z, then x: unlike a section cell index, y here spans the whole column.</summary>
    private int EntityKey(int x, int y, int z) =>
        ((y - Height.MinY) << EntityYShift) | (ChunkMath.ToLocal(z) << ChunkMath.ChunkSizeShift) | ChunkMath.ToLocal(x);

    private const int EntityYShift = 2 * ChunkMath.ChunkSizeShift;

    public bool TryGetEntity(int x, int y, int z, out BlockEntity entity) =>
        _entities.TryGetValue(EntityKey(x, y, z), out entity!);

    public void SetEntity(int x, int y, int z, BlockEntity entity)
    {
        _entities[EntityKey(x, y, z)] = entity;
        _dirty = true;
    }

    public bool RemoveEntity(int x, int y, int z, out BlockEntity entity)
    {
        if (!_entities.Remove(EntityKey(x, y, z), out entity!)) return false;
        _dirty = true;
        return true;
    }

    /// <summary>Visits each entity with its local cell (0..15, y, 0..15).</summary>
    public void ForEachEntity(Action<int, int, int, BlockEntity> visitor)
    {
        foreach (var (key, entity) in _entities)
            {
            visitor(ChunkMath.ToLocal(key), (key >> EntityYShift) + Height.MinY, ChunkMath.ToLocal(key >> ChunkMath.ChunkSizeShift), entity);
        }
    }

    // ---- falls in flight (owner thread only) ----

    private readonly List<PendingFall> _pendingFalls = new();

    /// <summary>Falling blocks whose cell was already cleared but which have not landed. Saved inside the column image.</summary>
    public IReadOnlyList<PendingFall> PendingFalls => _pendingFalls;

    /// <summary>Records a fall in this column and marks it for saving. Call in the same tick, before the origin cell is cleared.</summary>
    public PendingFall AddPendingFall(int localX, int localZ, int originY, int blockRuntimeId)
    {
        var fall = new PendingFall(localX, localZ, originY, blockRuntimeId);
        _pendingFalls.Add(fall);
        _dirty = true;
        return fall;
    }

    /// <summary>Install a fall while the column is being decoded — never on a published column.</summary>
    public void RestorePendingFall(PendingFall fall) => _pendingFalls.Add(fall);

    public bool RemovePendingFall(PendingFall fall)
    {
        if (!_pendingFalls.Remove(fall)) return false;
        _dirty = true;
        return true;
    }

    // ---- wire ----

    /// <summary>The LevelChunk payload for the column as it is now; any thread.</summary>
    public WirePayload GetWire()
    {
        lock (_wireGate)
        {
            // The version is read before the sections are, and a writer bumps it after changing a section: a change
            // racing the build leaves the cache tagged with the old version, so the next call rebuilds. It can never
            // tag stale bytes with a newer version.
            var version = Volatile.Read(ref _editVersion);
            if (version == _wireVersion) return _wire;

            _wire = BuildWire(version);
            _wireVersion = version;
            return _wire;
        }
    }

    private WirePayload BuildWire(int version)
    {
        var highest = 0;
        for (var i = _sections.Length - 1; i >= 0; i--)
        {
            if (_sections[i] is not { IsAllAir: false } && _liquid[i] is not { IsAllAir: false }) continue;
            highest = i;
            break;
        }

        var writer = new BinaryStream();
        for (var i = 0; i <= highest; i++)
            SubChunkWire.Write(ref writer, _sections[i], _liquid[i], Height.MinSectionIndex + i);

        // One biome section per section of the dimension: the client reads exactly its range (ADR §301).
        for (var i = 0; i < _sections.Length; i++)
        {
            writer.WriteByte(BiomePaletteHeader);
            writer.WriteVarInt(BiomeNetworkId);
        }

        writer.WriteByte(BiomeNetworkBorderBlocksEmpty);
        return new WirePayload(highest + 1, writer.GetBufferDisposing().ToArray(), version);
    }
}

/// <summary>
/// A block that has left its origin cell and is falling in this column. Gravity is vertical, so the column that held the origin is
/// the column of the landing: the record and the cell changes are one image and cannot be saved apart.
/// </summary>
sealed class PendingFall
{
    public PendingFall(int localX, int localZ, int originY, int blockRuntimeId)
    {
        LocalX = localX;
        LocalZ = localZ;
        OriginY = originY;
        BlockRuntimeId = blockRuntimeId;
    }

    public int LocalX { get; }
    public int LocalZ { get; }
    public int OriginY { get; }
    public int BlockRuntimeId { get; }

    /// <summary>Whether a live falling entity represents this record (memory only; set by gravity, never saved).</summary>
    public bool IsAdopted { get; set; }
}

/// <summary>A serialised LevelChunk body: how many subchunks it carries, the bytes, and the <see cref="WorldColumn.EditVersion"/> they reflect (or an older one if an edit raced the build).</summary>
readonly record struct WirePayload(int SubChunkCount, byte[] Payload, int Version);
