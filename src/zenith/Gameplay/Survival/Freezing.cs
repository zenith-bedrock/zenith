using Zenith.World;

namespace Zenith.Gameplay.Survival;

/// <summary>
/// Powder-snow freezing rules shared by players and mobs: standing in <see cref="Blocks.PowderSnow"/> builds up
/// <c>TicksFrozen</c> by 1 per tick to <see cref="MaxTicks"/> (7 seconds) and deals <see cref="Damage"/> of
/// <see cref="DamageSource.Freezing"/> every <see cref="DamageIntervalTicks"/> while at maximum; outside powder snow (or
/// while wearing leather armour) the body thaws by <see cref="ThawPerTick"/> per tick.
/// </summary>
static class Freezing
{
    public const int MaxTicks = 140;
    public const int ThawPerTick = 2;
    public const int DamageIntervalTicks = 40;
    public const float Damage = 2f;

    public static bool InPowderSnowAt(World.World world, float x, float y, float z)
    {
        var (bx, bz) = ((int)MathF.Floor(x), (int)MathF.Floor(z));
        var feet = (int)MathF.Floor(y + 0.1f);
        return (world.TryGetBlock(bx, feet, bz, out var below) && Blocks.IsPowderSnow(below)) ||
               (world.TryGetBlock(bx, feet + 1, bz, out var above) && Blocks.IsPowderSnow(above));
    }

    public static int Step(int current, bool inPowderSnow, bool immune, ulong tick, out bool hurt)
    {
        var next = inPowderSnow && !immune
            ? Math.Min(MaxTicks, current + 1)
            : Math.Max(0, current - ThawPerTick);

        hurt = next >= MaxTicks && !immune && tick % DamageIntervalTicks == 0;
        return next;
    }

    /// <summary>Wire <c>FreezingEffectStrength</c> (0..1) projected from <paramref name="ticksFrozen"/>.</summary>
    public static float StrengthOf(int ticksFrozen) => Math.Clamp(ticksFrozen / (float)MaxTicks, 0f, 1f);
}
