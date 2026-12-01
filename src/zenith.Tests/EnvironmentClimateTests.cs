using Xunit;
using Zenith.Gameplay.Filters;
using Zenith.Gameplay.WorldInteraction.Fire;
using Zenith.World;

namespace Zenith.Tests;

public sealed class EnvironmentClimateTests
{
    public EnvironmentClimateTests() => Blocks.EnsureLoaded();

    private sealed class FixedBiomeTerrain(OverworldBiomeKind biome) : ITerrainProvider
    {
        public TerrainColumn GetBaseColumn(int chunkX, int chunkZ) => FlatTerrainProvider.Instance.GetBaseColumn(chunkX, chunkZ);
        public int SampleBaseBlock(int x, int y, int z) => FlatTerrainProvider.Instance.SampleBaseBlock(x, y, z);
        public int SampleSpawnFeetY(int x, int z) => 64;
        public OverworldBiomeKind SampleBiome(int x, int z) => biome;
    }

    private static async Task<World.World> WorldIn(OverworldBiomeKind biome, int clearFromY = 60)
    {
        var world = new World.World(new InMemoryChunkStorage(), terrain: new FixedBiomeTerrain(biome));
        await world.GetOrCreateColumnAsync(0, 0);
        for (var x = 0; x < 16; x++)
            for (var z = 0; z < 16; z++)
            {
                world.SetBlock(x, clearFromY - 1, z, Blocks.Stone);
                for (var y = clearFromY; y <= DimensionHeight.Overworld.MaxY; y++)
                    world.SetBlock(x, y, z, Blocks.Air);
            }

        return world;
    }

    [Fact]
    public async Task Temperature_cools_with_altitude_above_sea_level_and_turns_hills_rain_into_snow()
    {
        var world = await WorldIn(OverworldBiomeKind.Hills);
        world.Level.Weather.Set(1, 10000);

        // Hills base temperature is 0.2, downfall 0.3: warm enough for rain at Y=64, cold enough for snow at Y=100 (0.2 - 36/600 = 0.14 <= 0.15).
        Assert.Equal(0.2f, world.Environment.Temperature(4, 64, 4), 4);
        Assert.Equal(Precipitation.Rain, world.Environment.PrecipitationAt(4, 64, 4));
        Assert.True(world.Environment.IsRainingAt(4, 64, 4));
        Assert.False(world.Environment.FreezesAt(4, 64, 4));

        Assert.Equal(0.14f, world.Environment.Temperature(4, 100, 4), 4);
        Assert.Equal(Precipitation.Snow, world.Environment.PrecipitationAt(4, 100, 4));
        Assert.True(world.Environment.IsSnowingAt(4, 100, 4));
        Assert.True(world.Environment.FreezesAt(4, 100, 4));

        // A solid roof blocks precipitation even while weather is active.
        world.SetBlock(4, 105, 4, Blocks.Stone);
        Assert.Equal(Precipitation.None, world.Environment.PrecipitationAt(4, 100, 4));
    }

    [Fact]
    public async Task Dry_desert_has_no_precipitation_and_does_not_rain_out_fire()
    {
        var desert = await WorldIn(OverworldBiomeKind.Desert);
        desert.Level.Weather.Set(1, 10000);

        Assert.Equal(0f, desert.Environment.Rainfall(8, 8));
        Assert.Equal(Precipitation.None, desert.Environment.PrecipitationAt(8, 64, 8));
        Assert.False(desert.Environment.IsRainingAt(8, 64, 8));

        desert.SetBlock(8, 63, 8, Blocks.OakLog);
        var fire = new FireSpread(desert, new Random(3), [], new Zenith.Gameplay.Policy.EnvironmentChangePolicies());
        var survived = 0;
        for (var i = 0; i < 20; i++)
        {
            desert.SetBlock(8, 63, 8, Blocks.OakLog);
            desert.SetBlock(8, 64, 8, Blocks.Fire);
            fire.Tick(8, 64, 8);
            if (Blocks.IsFire(desert.GetBlock(8, 64, 8))) survived++;
        }

        Assert.Equal(20, survived);
    }

    [Fact]
    public async Task Positional_climate_filters_evaluate_temperature_water_or_rain_and_snow_cover()
    {
        var hills = await WorldIn(OverworldBiomeKind.Hills);
        hills.Level.Weather.Set(1, 10000);

        var coldFilter = ParseFilter("""{"test":"is_temperature_value","operator":"<=","value":0.15}""");
        Assert.False(coldFilter.Matches(new FilterContext(hills, 4, 64, 4, 6000)));
        Assert.True(coldFilter.Matches(new FilterContext(hills, 4, 100, 4, 6000)));

        var wetFilter = ParseFilter("""{"test":"in_water_or_rain","value":true}""");
        Assert.True(wetFilter.Matches(new FilterContext(hills, 4, 64, 4, 6000)));
        Assert.False(wetFilter.Matches(new FilterContext(hills, 4, 100, 4, 6000))); // snowing, not raining
        hills.SetBlock(4, 100, 4, Blocks.Water);
        Assert.True(wetFilter.Matches(new FilterContext(hills, 4, 100, 4, 6000))); // in water

        var snowLayer = Blocks.Palette.Require("minecraft:snow_layer");
        hills.SetBlock(6, 64, 6, snowLayer);
        var snowCovered = ParseFilter("""{"test":"is_snow_covered","value":true}""");
        Assert.True(snowCovered.Matches(new FilterContext(hills, 6, 64, 6, 6000)));
        Assert.False(snowCovered.Matches(new FilterContext(hills, 2, 64, 2, 6000)));
    }

    private static Filter ParseFilter(string json)
    {
        using var doc = System.Text.Json.JsonDocument.Parse(json);
        return new FilterParser(FilterRegistry.Default).Parse(doc.RootElement, "test");
    }
}
