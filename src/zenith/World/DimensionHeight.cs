namespace Zenith.World;

/// <summary>
/// The vertical extent of a dimension, in whole sections (ADR §301): the overworld −64..319, the Nether 0..127, the End 0..255, as BDS
/// builds them (Dragonfly's and Falcon's dimension ranges). A column holds one section per 16 blocks of it, and the client reads its
/// sub-chunks and biomes for exactly that range.
/// </summary>
readonly record struct DimensionHeight(int MinY, int SectionCount)
{
    public static DimensionHeight Overworld { get; } = new(-64, 24);
    public static DimensionHeight Nether { get; } = new(0, 8);
    public static DimensionHeight End { get; } = new(0, 16);

    /// <summary>The height of BDS dimension <paramref name="dimensionId"/> (0 overworld, 1 Nether, 2 End).</summary>
    public static DimensionHeight Of(int dimensionId) => dimensionId switch
    {
        Dimension.OverworldWireId => Overworld,
        Dimension.NetherWireId => Nether,
        Dimension.EndWireId => End,
        _ => throw new ArgumentOutOfRangeException(nameof(dimensionId), dimensionId, "Not a dimension id."),
    };

    public int MaxY => MinY + SectionCount * Section.Edge - 1;

    /// <summary>The wire index of the lowest section (the sub-chunk y index).</summary>
    public int MinSectionIndex => MinY >> ChunkMath.ChunkSizeShift;

    public bool Contains(int y) => y >= MinY && y <= MaxY;

    /// <summary>The section slot holding <paramref name="y"/> (which must be inside the range).</summary>
    public int SectionIndexOf(int y) => (y - MinY) >> ChunkMath.ChunkSizeShift;
}

/// <summary>A column being generated: sections allocated on first write, built into a <see cref="TerrainColumn"/> once.</summary>
sealed class GeneratedColumn(DimensionHeight height)
{
    private readonly int[]?[] _ids = new int[]?[height.SectionCount];

    public DimensionHeight Height => height;

    /// <summary>Sets a cell (local x and z, world y); a y outside the range is ignored.</summary>
    public void Set(int localX, int y, int localZ, int runtimeId)
    {
        if (!height.Contains(y)) return;
        var index = height.SectionIndexOf(y);
        var ids = _ids[index];
        if (ids is null)
        {
            if (runtimeId == Blocks.Air) return;
            ids = new int[Section.Volume];
            Array.Fill(ids, Blocks.Air);
            _ids[index] = ids;
        }

        ids[Section.IndexOf(localX, y & 15, localZ)] = runtimeId;
    }

    public int Get(int localX, int y, int localZ)
    {
        if (!height.Contains(y)) return Blocks.Air;
        return _ids[height.SectionIndexOf(y)] is { } ids ? ids[Section.IndexOf(localX, y & 15, localZ)] : Blocks.Air;
    }

    public TerrainColumn Build(int biomeNetworkId)
    {
        var sections = new Section?[height.SectionCount];
        for (var i = 0; i < sections.Length; i++)
            if (_ids[i] is { } ids) sections[i] = Section.FromIds(ids);
        return new TerrainColumn(sections, biomeNetworkId);
    }
}
