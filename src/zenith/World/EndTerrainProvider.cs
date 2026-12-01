using Zenith.World.Noise;

namespace Zenith.World;

/// <summary>
/// The End (ADR §302): the central island and the outer islands of end stone from the game's density noise, the ten obsidian spikes
/// around the origin (two of them caged in iron bars) with their bedrock crystal bases, and the exit portal at the origin. A port of
/// Falcon's <c>TheEndGenerator</c> and <c>EndSpikes</c>, which follow the game: one Mersenne twister seeded with the low 32 bits of the
/// world seed feeds the noises in a fixed order.
/// </summary>
sealed class EndTerrainProvider : ITerrainProvider
{
    /// <summary>The End's biome: <c>minecraft:the_end</c>, BDS biome id 9.</summary>
    public const int TheEndBiomeId = 9;

    private const int DensityXz = 3;
    private const int DensityY = 33;
    private const float SpikeRingRadius = 42f;
    private const int SpikeCount = 10;
    private const int SpikeClearedFromY = 66;

    private readonly LegacyPerlinNoise _roughness;
    private readonly LegacyPerlinNoise _roughness2;
    private readonly LegacyPerlinNoise _detail;
    private readonly LegacySimplexNoise _islands;
    private readonly IReadOnlyList<EndSpike> _spikes;
    private readonly Lazy<int> _podiumY;

    public EndTerrainProvider(long seed)
    {
        var random = new MersenneTwister(unchecked((uint)seed));
        _roughness = new LegacyPerlinNoise(random, 16);
        _roughness2 = new LegacyPerlinNoise(random, 16);
        _detail = new LegacyPerlinNoise(random, 8);
        _islands = new LegacySimplexNoise(random);
        _spikes = CreateSpikes(unchecked((uint)seed));
        _podiumY = new Lazy<int>(() => TerrainTopAt(0, 0) + 1);
    }

    public static DimensionHeight Height => DimensionHeight.End;

    /// <summary>The ten spikes of this seed, in the game's order.</summary>
    public IReadOnlyList<EndSpike> Spikes => _spikes;

    /// <summary>Where the exit portal's centre stands: on the island's top at the origin.</summary>
    public (int X, int Y, int Z) ExitPortal => (0, _podiumY.Value, 0);

    public TerrainColumn GetBaseColumn(int chunkX, int chunkZ)
    {
        var column = new GeneratedColumn(Height);
        ForEachTerrainBlock(chunkX, chunkZ, (x, y, z) => column.Set(x, y, z, Blocks.EndStone));
        var originX = chunkX << 4;
        var originZ = chunkZ << 4;
        foreach (var spike in _spikes)
            PlaceSpike(spike, (x, y, z, id) =>
            {
                if (x >> 4 == chunkX && z >> 4 == chunkZ) column.Set(x - originX, y, z - originZ, id);
            });
        if (chunkX is 0 or -1 && chunkZ is 0 or -1)
            PlaceExitPortal((x, y, z, id) =>
            {
                if (x >> 4 == chunkX && z >> 4 == chunkZ) column.Set(x - originX, y, z - originZ, id);
            });
        return column.Build(TheEndBiomeId);
    }

    public int SampleBaseBlock(int x, int y, int z)
    {
        if (!Height.Contains(y)) return Blocks.Air;
        var column = GetBaseColumn(x >> 4, z >> 4);
        var section = column.Sections[Height.SectionIndexOf(y)];
        return section is null ? Blocks.Air : section.Get(x & 15, y & 15, z & 15);
    }

    /// <summary>Where a player arriving in the End stands: the obsidian platform's top (ADR §302), not a generated surface.</summary>
    public int SampleSpawnFeetY(int x, int z) => EndPlatform.Y;

    /// <summary>
    /// The island's top at a column from the terrain alone, 0 where there is none. The game reads its terrain this way to place the
    /// exit portal.
    /// </summary>
    public int TerrainTopAt(int x, int z)
    {
        var top = 0;
        var localX = x & 15;
        var localZ = z & 15;
        ForEachTerrainBlock(x >> 4, z >> 4, (bx, by, bz) =>
        {
            if (bx == localX && bz == localZ && by > top) top = by;
        });
        return top;
    }

    private static float Clamp(float value, float min, float max) => value < min ? min : value > max ? max : value;

    /// <summary>The height bias of one density column: the central island's cone, raised by any outer island nearby.</summary>
    private float IslandHeight(int chunkX, int chunkZ, int x, int z)
    {
        var centerX = (float)(chunkX * 2 + x);
        var centerZ = (float)(chunkZ * 2 + z);
        var height = Clamp(100f - MathF.Sqrt(centerZ * centerZ + centerX * centerX) * 8f, -100f, 80f);
        for (var i = -12; i <= 12; i++)
        {
            for (var j = -12; j <= 12; j++)
            {
                long islandX = chunkX + i;
                long islandZ = chunkZ + j;
                if (islandX * islandX + islandZ * islandZ <= 4096L || _islands.GetValue(islandX, islandZ) >= -0.9f) continue;
                var mix = unchecked(3439u * (uint)Math.Abs((int)islandX) + 147u * (uint)Math.Abs((int)islandZ));
                var dx = (float)(x - i * 2);
                var dz = (float)(z - j * 2);
                var island = 100f - MathF.Sqrt(dz * dz + dx * dx) * (mix % 13u + 9u);
                height = MathF.Max(Clamp(island, -100f, 80f), height);
            }
        }

        return height;
    }

    /// <summary>Visits every end stone cell of a chunk (local x, y, local z), interpolated from a 3×33×3 density grid.</summary>
    private void ForEachTerrainBlock(int chunkX, int chunkZ, Action<int, int, int> visit)
    {
        const int total = DensityXz * DensityXz * DensityY;
        Span<float> detail = stackalloc float[total];
        Span<float> roughness = stackalloc float[total];
        Span<float> roughness2 = stackalloc float[total];
        detail.Clear();
        roughness.Clear();
        roughness2.Clear();
        float px = chunkX * 2, pz = chunkZ * 2;
        _detail.Generate(detail, px, 0, pz, DensityXz, DensityY, DensityXz, 17.11f, 4.2775f);
        _roughness.Generate(roughness, px, 0, pz, DensityXz, DensityY, DensityXz, 1368.824f, 684.412f);
        _roughness2.Generate(roughness2, px, 0, pz, DensityXz, DensityY, DensityXz, 1368.824f, 684.412f);

        Span<float> density = stackalloc float[total];
        for (var i = 0; i < DensityXz; i++)
        {
            for (var j = 0; j < DensityXz; j++)
            {
                var island = IslandHeight(chunkX, chunkZ, i, j);
                for (var k = 0; k < DensityY; k++)
                {
                    var index = (i * DensityXz + j) * DensityY + k;
                    var low = roughness[index] * 0.001953125f;
                    var high = roughness2[index] * 0.001953125f;
                    var blend = (detail[index] / 10f + 1f) * 0.5f;
                    var value = blend > 1f ? high : blend >= 0f ? (high - low) * blend + low : low;
                    value = value + -8f + island;
                    if (k > 14)
                    {
                        var lowering = Clamp((k - 14) * 0.015625f, 0f, 1f);
                        value = lowering * -3000f + (1f - lowering) * value;
                    }
                    else if (k < 8)
                    {
                        var lowering = (8 - k) / 7f;
                        value = lowering * -30f + (1f - lowering) * value;
                    }

                    density[index] = value;
                }
            }
        }

        for (var i = 0; i < 2; i++)
        for (var j = 0; j < 2; j++)
        for (var k = 0; k < DensityY - 1; k++)
        {
            float At(Span<float> d, int x, int z, int y) => d[((i + x) * DensityXz + j + z) * DensityY + k + y];
            for (var localZ = 0; localZ < 8; localZ++)
            {
                var stepZ = localZ * 0.125f;
                var low0 = stepZ * (At(density, 0, 1, 0) - At(density, 0, 0, 0)) + At(density, 0, 0, 0);
                var high0 = stepZ * (At(density, 0, 1, 1) - At(density, 0, 0, 1)) + At(density, 0, 0, 1);
                var low1 = stepZ * (At(density, 1, 1, 0) - At(density, 1, 0, 0)) + At(density, 1, 0, 0);
                var high1 = stepZ * (At(density, 1, 1, 1) - At(density, 1, 0, 1)) + At(density, 1, 0, 1);
                for (var localX = 0; localX < 8; localX++)
                {
                    var stepX = localX * 0.125f;
                    var low = stepX * (low1 - low0) + low0;
                    var high = stepX * (high1 - high0) + high0;
                    var slope = high - low;
                    for (var localY = 0; localY < 4; localY++)
                    {
                        if (localY * 0.25f * slope + low <= 0f) continue;
                        visit((i << 3) + localX, (k << 2) + localY, (j << 3) + localZ);
                    }
                }
            }
        }
    }

    /// <summary>The game's 65536-entry sine table.</summary>
    private static float TableSine(float index) => (float)Math.Sin((ushort)(int)index * (2 * Math.PI) / 65536.0);

    /// <summary>The ten spikes: sizes shuffled by the seed, standing on a ring of radius 42.</summary>
    public static IReadOnlyList<EndSpike> CreateSpikes(uint seed)
    {
        var random = new MersenneTwister(seed);
        var sizes = new int[SpikeCount];
        for (var i = 0; i < SpikeCount; i++) sizes[i] = i;
        for (var i = 1; i < SpikeCount; i++)
        {
            var other = (int)(random.Next() % (uint)(i + 1));
            (sizes[i], sizes[other]) = (sizes[other], sizes[i]);
        }

        var spikes = new EndSpike[SpikeCount];
        for (var i = 0; i < SpikeCount; i++)
        {
            var angle = i * 0.31415927f + -3.1415927f;
            var index = (angle + angle) * 10430.378f;
            var size = sizes[i];
            spikes[i] = new EndSpike(
                (int)(TableSine(index + 16384f) * SpikeRingRadius), (int)(TableSine(index) * SpikeRingRadius),
                size / 3 + 2, size * 3 + 76, size is 1 or 2);
        }

        return spikes;
    }

    /// <summary>One spike: an obsidian cylinder, the air above it cleared, iron bars around a guarded top, and the crystal's bedrock.</summary>
    private static void PlaceSpike(EndSpike spike, Action<int, int, int, int> sink)
    {
        var radius = spike.Radius;
        for (var x = -radius; x <= radius; x++)
        for (var y = 0; y <= spike.Height + 10; y++)
        for (var z = -radius; z <= radius; z++)
        {
            if (x * x + z * z <= radius * radius + 1 && y < spike.Height) sink(spike.X + x, y, spike.Z + z, Blocks.Obsidian);
            else if (y >= SpikeClearedFromY) sink(spike.X + x, y, spike.Z + z, Blocks.Air);
        }

        if (spike.Guarded)
        {
            for (var x = -2; x <= 2; x++)
            for (var z = -2; z <= 2; z++)
            {
                if (Math.Abs(x) == 2 || Math.Abs(z) == 2)
                    for (var y = 0; y < 3; y++) sink(spike.X + x, spike.Height + y, spike.Z + z, Blocks.IronBars);
                sink(spike.X + x, spike.Height + 3, spike.Z + z, Blocks.IronBars);
            }
        }

        // the game sets the crystal on bedrock that keeps a fire burning
        sink(spike.X, spike.Height, spike.Z, Blocks.InfiniburnBedrock);
    }

    /// <summary>
    /// The exit portal as the game leaves it once the dragon is dead: a bedrock bowl with end portal blocks, a four-block bedrock pillar
    /// in the middle, torches on its sides. Zenith has no dragon fight, so the portal home is open from the start (ADR §302).
    /// </summary>
    private void PlaceExitPortal(Action<int, int, int, int> sink)
    {
        var (originX, originY, originZ) = ExitPortal;
        for (var x = -4; x <= 4; x++)
        for (var y = -1; y <= 32; y++)
        for (var z = -4; z <= 4; z++)
        {
            var distanceSquared = x * x + y * y + z * z;
            if (distanceSquared >= 13) continue;
            int id;
            if (y < 0) id = distanceSquared < 7 ? Blocks.Bedrock : Blocks.EndStone;
            else if (y > 0) id = Blocks.Air;
            else id = distanceSquared >= 7 ? Blocks.Bedrock : Blocks.EndPortal;
            sink(originX + x, originY + y, originZ + z, id);
        }

        for (var y = 0; y < 4; y++) sink(originX, originY + y, originZ, Blocks.Bedrock);
        sink(originX, originY + 2, originZ - 1, Blocks.TorchTo(TorchFacing.South));
        sink(originX, originY + 2, originZ + 1, Blocks.TorchTo(TorchFacing.North));
        sink(originX - 1, originY + 2, originZ, Blocks.TorchTo(TorchFacing.East));
        sink(originX + 1, originY + 2, originZ, Blocks.TorchTo(TorchFacing.West));
    }
}

/// <summary>One End spike: its centre, radius, height, and whether iron bars cage its top.</summary>
readonly record struct EndSpike(int X, int Z, int Radius, int Height, bool Guarded);

/// <summary>Where an arrival from the overworld lands in the End: the obsidian platform the game builds at (100, 49, 0) (ADR §302).</summary>
static class EndPlatform
{
    public const int X = 100;
    public const int Y = 50;
    public const int Z = 0;
}
