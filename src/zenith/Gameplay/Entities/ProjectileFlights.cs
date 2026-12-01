using System.Reflection;
using System.Text.Json;

namespace Zenith.Gameplay.Entities;

/// <summary>
/// One projectile's flight, from the BDS pack's <c>minecraft:projectile</c> (ADR §224): launch speed in blocks a tick, gravity, the
/// speed kept a tick in air and in water, degrees added to the pitch, and the launch spread.
/// </summary>
sealed record ProjectileFlight(
    float Power, float Gravity, float Inertia, float LiquidInertia, float AngleOffset, float UncertaintyBase, float UncertaintyMultiplier)
{
    /// <summary>The pack's <c>impact_damage</c> with a <c>power_multiplier</c> (ADR §400): an arrow's damage, from its speed.</summary>
    public SpeedImpact? Impact { get; init; }

    /// <summary>Seconds a projectile that sticks in the ground shakes for (the pack's <c>stick_in_ground.shake_time</c>); null when it does not stick.</summary>
    public float? StickShakeTime { get; init; }
}

/// <summary>
/// The embedded <c>data/projectiles.json</c>, written by <c>bedrock-data pack-tables</c> from the behaviour packs (ADR §224). The numbers
/// are the pack's; which projectiles exist and which form of each is launched are Zenith's.
/// </summary>
static class ProjectileFlights
{
    public const string ResourceName = "projectiles.json";

    private static readonly Lazy<IReadOnlyDictionary<string, ProjectileFlight>> Loaded = new(Load);

    public static ProjectileFlight Arrow => Get("Arrow");
    public static ProjectileFlight PlayerArrow => Get("PlayerArrow");
    public static ProjectileFlight CrossbowArrow => Get("CrossbowArrow");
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
                Number("uncertaintyBase"), Number("uncertaintyMultiplier"))
            {
                Impact = row.TryGetProperty("powerMultiplier", out var multiplier)
                    ? new SpeedImpact(multiplier.GetSingle(), (int)Number("damageMin"), (int)Number("damageMax"))
                    : null,
                StickShakeTime = row.TryGetProperty("stickShakeTime", out var shake) ? shake.GetSingle() : null,
            };
            if (flight.Impact is { } impact && (impact.PowerMultiplier < 0f || impact.Min < 0 || impact.Max < impact.Min))
                throw new InvalidDataException($"{ResourceName}: '{name}' has an impossible impact {impact}.");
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
