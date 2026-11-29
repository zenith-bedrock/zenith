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
    public const int RefillPerTick = 4;

    /// <summary>One tick of breathing: the new air supply, and whether it just ran out and the body must take drowning damage.</summary>
    public static int Breathe(int air, bool headUnderWater, out bool drowning)
    {
        drowning = false;
        if (headUnderWater)
        {
            if (--air > DrownThreshold) return air;
            drowning = true;
            return 0;
        }
        return air < MaxAirSupply ? Math.Min(MaxAirSupply, Math.Max(0, air) + RefillPerTick) : air;
    }
}
