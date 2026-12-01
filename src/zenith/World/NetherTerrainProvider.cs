using Zenith.World.Noise;

namespace Zenith.World;

/// <summary>
/// The Nether's terrain (ADR §302): netherrack from the game's density noise, a lava sea up to y 31, and the bedrock floor and roof the
/// game lays with its per-chunk random. A port of Falcon's <c>NetherGenerator</c> terrain pass and the bedrock lines of its surface
/// builder: one Mersenne twister seeded with the low 32 bits of the world seed draws the noises in the game's order, including the
/// stacks only drawn to advance it.
/// </summary>
sealed class NetherTerrainProvider : ITerrainProvider
{
    /// <summary>The Nether's biome until its biome map exists (9g): <c>minecraft:hell</c> (Nether Wastes), BDS biome id 8.</summary>
    public const int NetherWastesBiomeId = 8;

    public const int LavaLevel = 31;

    private const int DensityXz = 5;
    private const int DensityY = 17;
    private const int CellHeight = 8;

    // exact bit patterns, one unit off the nearest float of the decimal values
    private static readonly float LimitXzScale = BitConverter.Int32BitsToSingle(0x445634BC);
    private static readonly float LimitYScale = BitConverter.Int32BitsToSingle(0x4500A78C);
    private static readonly float MainXzScale = BitConverter.Int32BitsToSingle(0x4111C3CA);
    private static readonly float MainYScale = BitConverter.Int32BitsToSingle(0x4211C3C8);

    private readonly LegacyPerlinNoise _minLimit;
    private readonly LegacyPerlinNoise _maxLimit;
    private readonly LegacyPerlinNoise _main;
    private readonly float[] _offsets = new float[DensityY];

    public NetherTerrainProvider(long seed)
    {
        var random = new MersenneTwister(unchecked((uint)seed));
        _minLimit = new LegacyPerlinNoise(random, 16);
        _maxLimit = new LegacyPerlinNoise(random, 16);
        _main = new LegacyPerlinNoise(random, 8);
        // The game draws its surface noises from the same twister next; they shape nothing here yet, but the order is the seed's.

        for (var k = 0; k < DensityY; k++)
        {
            var distance = k >= 9 ? 16f - k : k;
            var index = k * 3.1415927f * 6f / 17f * 10430.378f + 16384f;
            var cosine = (float)Math.Sin((ushort)(int)index * 6.283185307179586 / 65536.0);
            _offsets[k] = cosine + cosine;
            if (distance < 4f) _offsets[k] += (4f - distance) * (4f - distance) * (4f - distance) * -10f;
        }
    }

    public static DimensionHeight Height => DimensionHeight.Nether;

    public TerrainColumn GetBaseColumn(int chunkX, int chunkZ)
    {
        var column = new GeneratedColumn(Height);
        GenerateTerrain(chunkX, chunkZ, column);
        PlaceBedrock(chunkX, chunkZ, column);
        return column.Build(NetherWastesBiomeId);
    }

    public int SampleBaseBlock(int x, int y, int z)
    {
        if (!Height.Contains(y)) return Blocks.Air;
        var section = GetBaseColumn(x >> 4, z >> 4).Sections[Height.SectionIndexOf(y)];
        return section is null ? Blocks.Air : section.Get(x & 15, y & 15, z & 15);
    }

    /// <summary>
    /// The lowest standing room above the lava sea at a column: solid ground under two cells of air. The Nether has no surface to stand
    /// on from above (its roof is bedrock), so a player placed here by a portal or a saved pose lands inside the cavern.
    /// </summary>
    public int SampleSpawnFeetY(int x, int z)
    {
        var column = GetBaseColumn(x >> 4, z >> 4);
        int At(int y) => column.Sections[Height.SectionIndexOf(y)] is { } s ? s.Get(x & 15, y & 15, z & 15) : Blocks.Air;
        for (var y = LavaLevel + 1; y < Height.MaxY - 2; y++)
            if (At(y - 1) == Blocks.Netherrack && Blocks.IsAir(At(y)) && Blocks.IsAir(At(y + 1)))
                return y;
        return LavaLevel + 1;
    }

    private void GenerateTerrain(int chunkX, int chunkZ, GeneratedColumn column)
    {
        const int total = DensityXz * DensityXz * DensityY;
        Span<float> minLimit = stackalloc float[total];
        Span<float> maxLimit = stackalloc float[total];
        Span<float> main = stackalloc float[total];
        minLimit.Clear();
        maxLimit.Clear();
        main.Clear();
        float px = chunkX * 4, pz = chunkZ * 4;
        _main.Generate(main, px, 0, pz, DensityXz, DensityY, DensityXz, MainXzScale, MainYScale);
        _minLimit.Generate(minLimit, px, 0, pz, DensityXz, DensityY, DensityXz, LimitXzScale, LimitYScale);
        _maxLimit.Generate(maxLimit, px, 0, pz, DensityXz, DensityY, DensityXz, LimitXzScale, LimitYScale);

        Span<float> density = stackalloc float[total];
        for (var index = 0; index < total; index++)
        {
            var k = index % DensityY;
            var low = minLimit[index] * 0.001953125f;
            var high = maxLimit[index] * 0.001953125f;
            var blend = (main[index] / 10f + 1f) * 0.5f;
            var value = blend > 1f ? high : blend >= 0f ? (high - low) * blend + low : low;
            value -= _offsets[k];
            if (k == 14) value = value * 0.6666666f + -3.3333335f;
            else if (k == 15) value = value * 0.3333333f + -6.666667f;
            else if (k == 16) value = value * 0f + -10f;
            density[index] = value;
        }

        for (var cellX = 0; cellX < 4; cellX++)
        for (var cellZ = 0; cellZ < 4; cellZ++)
        for (var k = 0; k < DensityY - 1; k++)
        {
            float At(Span<float> d, int x, int z, int y) => d[((cellX + x) * DensityXz + cellZ + z) * DensityY + k + y];
            for (var localZ = 0; localZ < 4; localZ++)
            {
                var stepZ = localZ * 0.25f;
                var low0 = (At(density, 0, 1, 0) - At(density, 0, 0, 0)) * stepZ + At(density, 0, 0, 0);
                var high0 = (At(density, 0, 1, 1) - At(density, 0, 0, 1)) * stepZ + At(density, 0, 0, 1);
                var lowDelta = ((At(density, 1, 1, 0) - At(density, 1, 0, 0)) * stepZ + At(density, 1, 0, 0)) - low0;
                var highDelta = ((At(density, 1, 1, 1) - At(density, 1, 0, 1)) * stepZ + At(density, 1, 0, 1)) - high0;
                for (var localX = 0; localX < 4; localX++)
                {
                    var stepX = localX * 0.25f;
                    var low = lowDelta * stepX + low0;
                    var slope = (stepX * highDelta + high0) - low;
                    for (var localY = 0; localY < CellHeight; localY++)
                    {
                        var x = cellX * 4 + localX;
                        var y = k * CellHeight + localY;
                        var z = cellZ * 4 + localZ;
                        if (slope * (localY * 0.125f) + low > 0f) column.Set(x, y, z, Blocks.Netherrack);
                        else if (y <= LavaLevel) column.Set(x, y, z, Blocks.Lava);
                    }
                }
            }
        }
    }

    /// <summary>The floor (y 0 up to 1..4) then the roof (y 127 down by 0..4), from a twister seeded by the chunk, in the game's order.</summary>
    private static void PlaceBedrock(int chunkX, int chunkZ, GeneratedColumn column)
    {
        var chunkSeed = unchecked((uint)-245998635 * (uint)chunkZ - 1724254968u * (uint)chunkX);
        var random = new MersenneTwister(chunkSeed);
        for (var x = 0; x < 16; x++)
        for (var z = 0; z < 16; z++)
        {
            var top = random.NextInt(4) + 1;
            for (var y = 0; y <= top; y++) column.Set(x, y, z, Blocks.Bedrock);
        }

        for (var x = 0; x < 16; x++)
        for (var z = 0; z < 16; z++)
        {
            var depth = random.NextInt(5);
            for (var y = Height.MaxY - depth; y <= Height.MaxY; y++) column.Set(x, y, z, Blocks.Bedrock);
        }
    }
}
