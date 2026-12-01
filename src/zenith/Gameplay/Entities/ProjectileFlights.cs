using System.Reflection;
using System.Text.Json;

namespace Zenith.Gameplay.Entities;

/// <summary>
/// One projectile's flight, from the BDS pack's <c>minecraft:projectile</c> (ADR §224): launch speed in blocks a tick, gravity, the
/// speed kept a tick in air and in water, degrees added to the pitch, and the launch spread.
/// </summary>
sealed record ProjectileFlight(
    float Power, float Gravity, float Inertia, float LiquidInertia, float AngleOffset, float UncertaintyBase, float UncertaintyMultiplier);

/// <summary>
/// The embedded <c>data/projectiles.json</c>, written by <c>bedrock-data pack-tables</c> from the behaviour packs (ADR §224). The numbers
/// are the pack's; which projectiles exist and which form of each is launched are Zenith's.
/// </summary>
static class ProjectileFlights
{
    public const string ResourceName = "projectiles.json";

    private static readonly Lazy<IReadOnlyDictionary<string, ProjectileFlight>> Loaded = new(Load);

    public static ProjectileFlight Arrow => Get("Arrow");
    public static ProjectileFlight Snowball => Get("Snowball");
    public static ProjectileFlight SplashPotion => Get("SplashPotion");
    public static ProjectileFlight LingeringPotion => Get("LingeringPotion");

    public static ProjectileFlight Get(string name) =>
        Loaded.Value.TryGetValue(name, out var flight)
            ? flight
            : throw new KeyNotFoundException($"No projectile named '{name}' in {ResourceName}.");

    internal static IReadOnlyDictionary<string, ProjectileFlight> Parse(Stream stream)
    {
        using var document = JsonDocument.Parse(stream);
        var byName = new Dictionary<string, ProjectileFlight>(StringComparer.Ordinal);
        foreach (var row in document.RootElement.GetProperty("projectiles").EnumerateArray())
        {
            var name = row.GetProperty("name").GetString() ?? throw new InvalidDataException($"{ResourceName}: a row has no name.");
            float Number(string field) => row.GetProperty(field).GetSingle();
            var flight = new ProjectileFlight(
                Number("power"), Number("gravity"), Number("inertia"), Number("liquidInertia"), Number("angleOffset"),
                Number("uncertaintyBase"), Number("uncertaintyMultiplier"));
            if (!(flight.Power > 0f) || flight.Gravity < 0f || flight.Inertia is < 0f or > 1f || flight.LiquidInertia is < 0f or > 1f)
                throw new InvalidDataException($"{ResourceName}: '{name}' has an impossible flight {flight}.");
            if (!byName.TryAdd(name, flight)) throw new InvalidDataException($"{ResourceName}: '{name}' is defined twice.");
        }

        return byName;
    }

    private static IReadOnlyDictionary<string, ProjectileFlight> Load()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"Embedded resource '{ResourceName}' not found.");
        return Parse(stream);
    }
}
