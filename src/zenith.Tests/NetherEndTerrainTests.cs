using System.Text.Json;
using Xunit;
using Zenith.World;
using Zenith.World.Noise;

namespace Zenith.Tests;

/// <summary>ADR §302: the Nether and the End generate their vanilla terrain (a port of Falcon's passes, which follow the game).</summary>
public sealed class NetherEndTerrainTests
{
    public NetherEndTerrainTests() => Blocks.EnsureLoaded();

    private static int At(TerrainColumn column, DimensionHeight height, int localX, int y, int localZ) =>
        column.Sections[height.SectionIndexOf(y)] is { } section ? section.Get(localX, y & 15, localZ) : Blocks.Air;

    [Fact]
    public void The_twister_is_MT19937()
    {
        var random = new MersenneTwister(5489);
        Assert.Equal(3499211612u, random.Next());
        Assert.Equal(581869302u, random.Next());
        Assert.Equal(3890346734u, random.Next());
        for (var i = 3; i < 9999; i++) random.Next();
        Assert.Equal(4123659995u, random.Next()); // the C++ standard's check on the 10000th draw
    }

    [Fact]
    public void A_nether_column_has_its_bedrock_floor_and_roof_netherrack_and_a_lava_sea()
    {
        var nether = new NetherTerrainProvider(1234);
        var height = DimensionHeight.Nether;
        var allowed = new HashSet<int> { Blocks.Bedrock, Blocks.Netherrack, Blocks.Lava, Blocks.Air };
        foreach (var (cx, cz) in new[] { (0, 0), (5, -3), (-20, 17) })
        {
            var column = nether.GetBaseColumn(cx, cz);
            Assert.Equal(height.SectionCount, column.Sections.Length);
            Assert.Equal(NetherTerrainProvider.NetherWastesBiomeId, column.BiomeNetworkId);
            for (var x = 0; x < 16; x++)
            for (var z = 0; z < 16; z++)
            {
                Assert.Equal(Blocks.Bedrock, At(column, height, x, 0, z));
                Assert.Equal(Blocks.Bedrock, At(column, height, x, 127, z));
                for (var y = 0; y <= 127; y++)
                {
                    var block = At(column, height, x, y, z);
                    Assert.Contains(block, allowed);
                    if (block == Blocks.Bedrock) Assert.True(y <= 5 || y >= 123, $"bedrock at y {y}");
                    if (block == Blocks.Lava) Assert.True(y <= NetherTerrainProvider.LavaLevel, $"lava at y {y}");
                }
            }
        }
    }

    [Fact]
    public void The_nether_has_caverns_and_a_lava_sea()
    {
        var nether = new NetherTerrainProvider(1234);
        int air = 0, lava = 0, netherrack = 0;
        for (var cx = 0; cx < 4; cx++)
        for (var cz = 0; cz < 4; cz++)
        {
            var column = nether.GetBaseColumn(cx, cz);
            for (var x = 0; x < 16; x++)
            for (var z = 0; z < 16; z++)
            for (var y = 0; y < 128; y++)
            {
                var block = At(column, DimensionHeight.Nether, x, y, z);
                if (block == Blocks.Air) air++;
                else if (block == Blocks.Lava) lava++;
                else if (block == Blocks.Netherrack) netherrack++;
            }
        }

        Assert.True(air > 0 && lava > 0 && netherrack > 0, $"air {air}, lava {lava}, netherrack {netherrack}");
        Assert.True(netherrack > air / 4, $"netherrack {netherrack} against air {air}");
    }

    [Fact]
    public void The_same_seed_gives_the_same_terrain_and_another_seed_differs()
    {
        static string Fingerprint(ITerrainProvider provider, DimensionHeight height)
        {
            var column = provider.GetBaseColumn(3, -2);
            var cells = new System.Text.StringBuilder();
            for (var y = height.MinY; y <= height.MaxY; y += 3)
                cells.Append(At(column, height, 7, y, 9)).Append(',');
            return cells.ToString();
        }

        Assert.Equal(Fingerprint(new NetherTerrainProvider(7), DimensionHeight.Nether), Fingerprint(new NetherTerrainProvider(7), DimensionHeight.Nether));
        Assert.NotEqual(Fingerprint(new NetherTerrainProvider(7), DimensionHeight.Nether), Fingerprint(new NetherTerrainProvider(8), DimensionHeight.Nether));
        Assert.Equal(new EndTerrainProvider(7).TerrainTopAt(30, 30), new EndTerrainProvider(7).TerrainTopAt(30, 30));
    }

    [Fact]
    public void The_end_has_its_central_island_and_open_void_beyond_it()
    {
        var end = new EndTerrainProvider(42);
        var top = end.TerrainTopAt(0, 0);
        Assert.InRange(top, 40, 80);
        var top20 = end.TerrainTopAt(20, 20);
        Assert.True(top20 > 0, "the central island reaches (20, 20)");
        Assert.Equal(Blocks.EndStone, end.SampleBaseBlock(20, top20, 20));
        Assert.Equal(Blocks.Air, end.SampleBaseBlock(20, top20 + 1, 20));
        Assert.Equal(0, end.TerrainTopAt(500, 0)); // between the central island and the outer islands (beyond 1024): void
    }

    [Fact]
    public void The_exit_portal_stands_on_the_island_with_end_portal_blocks_around_a_bedrock_pillar()
    {
        var end = new EndTerrainProvider(42);
        var (x, y, z) = end.ExitPortal;
        Assert.Equal(end.TerrainTopAt(0, 0) + 1, y);
        Assert.Equal(Blocks.Bedrock, end.SampleBaseBlock(x, y, z));
        Assert.Equal(Blocks.Bedrock, end.SampleBaseBlock(x, y + 3, z));
        Assert.Equal(Blocks.EndPortal, end.SampleBaseBlock(x + 1, y, z));
        Assert.Equal(Blocks.EndPortal, end.SampleBaseBlock(x - 1, y, z - 1));
        Assert.Equal(Blocks.Bedrock, end.SampleBaseBlock(x + 3, y, z)); // the rim
    }

    [Fact]
    public void The_ten_spikes_stand_on_a_ring_with_two_caged()
    {
        var end = new EndTerrainProvider(99);
        var spikes = end.Spikes;
        Assert.Equal(10, spikes.Count);
        Assert.Equal(2, spikes.Count(s => s.Guarded));
        Assert.All(spikes, spike =>
        {
            Assert.InRange(Math.Sqrt(spike.X * spike.X + spike.Z * spike.Z), 40, 43);
            Assert.InRange(spike.Height, 76, 103);
            Assert.InRange(spike.Radius, 2, 5);
        });
        Assert.Equal(10, spikes.Select(s => s.Height).Distinct().Count());

        var spike = spikes[0];
        Assert.Equal(Blocks.Obsidian, end.SampleBaseBlock(spike.X, spike.Height - 1, spike.Z));
        Assert.Equal(Blocks.Obsidian, end.SampleBaseBlock(spike.X, 70, spike.Z));
        Assert.Equal(Blocks.InfiniburnBedrock, end.SampleBaseBlock(spike.X, spike.Height, spike.Z));
    }

    [Fact]
    public void The_nether_and_end_biome_ids_are_hell_and_the_end_in_the_BDS_biome_list()
    {
        using var stream = typeof(BiomeCatalog).Assembly.GetManifestResourceStream(BiomeCatalog.VanillaBiomesResourceName)!;
        using var doc = JsonDocument.Parse(stream);
        var strings = doc.RootElement.GetProperty("strings").EnumerateArray().Select(s => s.GetString()).ToArray();
        string NameAt(int index) => strings[doc.RootElement.GetProperty("biomes")[index].GetProperty("name_index").GetInt32()]!;

        Assert.Equal("minecraft:hell", NameAt(NetherTerrainProvider.NetherWastesBiomeId));
        Assert.Equal("minecraft:the_end", NameAt(EndTerrainProvider.TheEndBiomeId));
    }

    [Fact]
    public void The_nether_spawn_feet_stand_on_netherrack_above_the_lava()
    {
        var nether = new NetherTerrainProvider(5);
        var y = nether.SampleSpawnFeetY(8, 8);
        Assert.True(y > NetherTerrainProvider.LavaLevel);
        Assert.Equal(Blocks.Netherrack, nether.SampleBaseBlock(8, y - 1, 8));
        Assert.Equal(Blocks.Air, nether.SampleBaseBlock(8, y, 8));
    }
}
