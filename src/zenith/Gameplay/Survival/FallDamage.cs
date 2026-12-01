namespace Zenith.Gameplay.Survival;

/// <summary>
/// The damage of a landing (ADR §217): one point per started block fallen beyond the safe three, plus one safe block per Jump Boost
/// level, scaled by what the player lands on. A slime block takes the whole fall, a hay bale or a honey block four fifths of it, and
/// a bed half.
/// </summary>
static class FallDamage
{
    /// <summary>Blocks a player falls before the landing hurts.</summary>
    public const float SafeDistance = 3f;

    /// <summary>The landing blocks that soften a fall, by name, and the share of the damage that is left.</summary>
    private static readonly Dictionary<string, float> LandingShare = new(StringComparer.Ordinal)
    {
        ["minecraft:slime"] = 0f,
        ["minecraft:hay_block"] = 0.2f,
        ["minecraft:honey_block"] = 0.2f,
        ["minecraft:bed"] = 0.5f
    };

    public static float Of(float fallDistance, int jumpBoostLevel, string? landingBlock)
    {
        var beyond = fallDistance - SafeDistance - Math.Max(0, jumpBoostLevel);
        if (beyond <= 0f) return 0f;
        var share = landingBlock is not null && LandingShare.TryGetValue(landingBlock, out var s) ? s : 1f;
        // The share scales the distance, and the damage is rounded up after: ceil((fall - 3 - jump boost) × share).
        return MathF.Ceiling(beyond * share);
    }
}
