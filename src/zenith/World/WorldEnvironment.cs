namespace Zenith.World;

/// <summary>What falls from the sky at one block cell right now.</summary>
enum Precipitation
{
    None,
    Rain,
    Snow,
}

/// <summary>
/// Read-only environmental and climate queries over a <see cref="World"/> in BDS terms (plan 005 phase E): light, sky
/// exposure, biome climate (<c>minecraft:climate</c>), height-adjusted temperature and positional precipitation.
/// <see cref="LightModel"/> and <see cref="WeatherState"/> sit behind this facade so sun burning, fire, random ticks,
/// filters and lightning ask one place.
/// </summary>
sealed class WorldEnvironment(World world, BiomeCatalog? biomes = null)
{
    private readonly BiomeCatalog _biomes = biomes ?? BiomeCatalog.Default;

    /// <summary>At or below this temperature precipitation falls as snow and exposed source water freezes (vanilla / Dragonfly).</summary>
    public const float FreezeTemperatureThreshold = 0.15f;

    /// <summary>Height above which temperature begins dropping by <see cref="LapsePerBlock"/> per block.</summary>
    public const int SeaLevelY = 64;

    /// <summary>Temperature lapse per block above <see cref="SeaLevelY"/> (1 degree every 600 blocks).</summary>
    public const float LapsePerBlock = 1f / 600f;

    public BiomeInfo BiomeAt(int x, int z) => _biomes.Of(world.SampleBiome(x, z));

    /// <summary>Biome temperature at <paramref name="x"/>, <paramref name="z"/> cooled by altitude above <see cref="SeaLevelY"/>.</summary>
    public float Temperature(int x, int y, int z)
    {
        var temp = BiomeAt(x, z).Temperature;
        return y > SeaLevelY ? temp - (y - SeaLevelY) * LapsePerBlock : temp;
    }

    /// <summary>The biome's <c>downfall</c> (0 in dry biomes such as desert).</summary>
    public float Rainfall(int x, int z) => BiomeAt(x, z).Downfall;

    /// <summary>Whether nothing above the cell filters sky light.</summary>
    public bool SkyExposed(int x, int y, int z) => LightModel.SeesSky(world, x, y, z);

    /// <summary>Effective brightness (0..15) of the cell at <paramref name="worldTime"/>.</summary>
    public int Light(int x, int y, int z, int worldTime, bool adjustForWeather = true) =>
        LightModel.Brightness(world, x, y, z, worldTime, adjustForWeather);

    public int BlockLight(int x, int y, int z) => LightModel.BlockLight(world, x, y, z);

    public int SkyLight(int x, int y, int z) => LightModel.SkyLight(world, x, y, z);

    /// <summary>
    /// What falls into (<paramref name="x"/>, <paramref name="y"/>, <paramref name="z"/>) right now: requires active world weather,
    /// a biome with positive downfall, and an unobstructed path to the sky; cold cells receive snow, warm ones rain.
    /// </summary>
    public Precipitation PrecipitationAt(int x, int y, int z)
    {
        if (!world.Level.Weather.Raining) return Precipitation.None;
        var biome = BiomeAt(x, z);
        if (biome.Downfall <= 0f || !SkyExposed(x, y, z)) return Precipitation.None;
        var temp = y > SeaLevelY ? biome.Temperature - (y - SeaLevelY) * LapsePerBlock : biome.Temperature;
        return temp <= FreezeTemperatureThreshold ? Precipitation.Snow : Precipitation.Rain;
    }

    public bool IsRainingAt(int x, int y, int z) => PrecipitationAt(x, y, z) == Precipitation.Rain;

    public bool IsSnowingAt(int x, int y, int z) => PrecipitationAt(x, y, z) == Precipitation.Snow;

    /// <summary>Whether the altitude-adjusted temperature at the cell is cold enough for snow and ice.</summary>
    public bool FreezesAt(int x, int y, int z) => Temperature(x, y, z) <= FreezeTemperatureThreshold;
}
