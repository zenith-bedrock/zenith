namespace Zenith.Gameplay.Survival;

/// <summary>
/// Breath under water, for any living body (ADR §171, §191). With the head under water the breath runs down a tick at a time from
/// <see cref="MaxAirSupply"/>; at <see cref="DrownThreshold"/> the body takes <see cref="DrownDamage"/> and the count restarts from zero, so
/// drowning hurts about once a second. Surfacing refills it quickly.
/// </summary>
static class Breathing
{
    public const int MaxAirSupply = 300;
    public const int DrownThreshold = -20;
    public const float DrownDamage = 2f;
    /// <summary>Air regained a tick out of water: five, as Falcon refills both players and mobs (ADR §220).</summary>
    public const int RefillPerTick = 5;

    /// <summary>One tick of breathing: the new air supply, and whether it just ran out and the body must take drowning damage.</summary>
    public static int Breathe(int air, bool headUnderWater, out bool drowning) =>
        Breathe(air, breathing: !headUnderWater, MaxAirSupply, out drowning);

    /// <summary>
    /// One tick for a body that <paramref name="breathing"/> or not in what its head is in (ADR §220): breathing refills toward
    /// <paramref name="maxAir"/>, not breathing runs the breath down and drowns the body when it is spent.
    /// </summary>
    public static int Breathe(int air, bool breathing, int maxAir, out bool drowning)
    {
        drowning = false;
        if (!breathing)
        {
            if (--air > DrownThreshold) return air;
            drowning = true;
            return 0;
        }
        return air < maxAir ? Math.Min(maxAir, Math.Max(0, air) + RefillPerTick) : air;
    }
}
