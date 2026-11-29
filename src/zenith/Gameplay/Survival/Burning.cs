using Zenith.World;

namespace Zenith.Gameplay.Survival;

/// <summary>
/// The rules of being on fire, shared by players and mobs (plan 004 item 8). Fire or lava sets a body alight for a while; an
/// alight body takes <see cref="Damage"/> every <see cref="DamageIntervalTicks"/> until the time runs out, and water at the feet
/// puts it out at once. Contact renews the time but never shortens it.
/// </summary>
static class Burning
{
    public const int FireIgniteTicks = 160;
    public const int LavaIgniteTicks = 300;
    public const int DamageIntervalTicks = 20;
    public const float Damage = 1f;

    /// <summary>What the cells around a body's feet do to it: <see cref="Extinguish"/>, 0 for nothing, or the ticks it is set alight for.</summary>
    public const int Extinguish = -1;

    public static int ContactAt(World.World world, float x, float y, float z, bool alight = false)
    {
        var (bx, bz) = ((int)MathF.Floor(x), (int)MathF.Floor(z));
        var feet = (int)MathF.Floor(y + 0.1f);
        if (world.TryGetBlock(bx, feet, bz, out var below))
        {
            var fluid = world.FluidAt(bx, feet, bz); // the water a waterlogged block holds counts too (ADR §189)
            if (fluid == FluidType.Water || Blocks.IsPowderSnow(below)) return Extinguish;
            if (fluid == FluidType.Lava) return LavaIgniteTicks;
            if (IgnitesAt(below, ContactPlace.In) is var ticks and > 0) return ticks;
        }

        if (world.TryGetBlock(bx, feet + 1, bz, out var above))
        {
            if (Blocks.IsPowderSnow(above)) return Extinguish;
            if (IgnitesAt(above, ContactPlace.In) is var ticks and > 0) return ticks;
        }

        if (world.TryGetBlock(bx, feet - 1, bz, out var under) && IgnitesAt(under, ContactPlace.On) is var underTicks and > 0)
            return underTicks;

        // Rain falling on a body that is alight puts it out (only asked of a burning body: it scans the sky above).
        return alight && world.Environment.IsRainingAt(bx, feet + 1, bz) ? Extinguish : 0;
    }

    /// <summary>Fire sets a body alight; so does a block whose contact says so (a lit campfire, ADR §189).</summary>
    private static int IgnitesAt(int block, ContactPlace place) =>
        place == ContactPlace.In && Blocks.IsFire(block) ? FireIgniteTicks
        : Blocks.ContactOf(block) is { IgniteTicks: > 0 } contact && contact.Place == place ? contact.IgniteTicks
        : 0;

    /// <summary>
    /// The contact damage a body at the given feet position takes on <paramref name="tick"/> (ADR §189): from the block its feet are in or,
    /// for a contact that applies on top, the block under them. False when none falls on this tick.
    /// </summary>
    public static bool TryContactDamage(World.World world, float x, float y, float z, ulong tick, out DamageSource source, out float amount)
    {
        var (bx, bz) = ((int)MathF.Floor(x), (int)MathF.Floor(z));
        var feet = (int)MathF.Floor(y + 0.1f);
        return TryHurt(world, bx, feet, bz, ContactPlace.In, tick, out source, out amount) ||
               TryHurt(world, bx, feet - 1, bz, ContactPlace.On, tick, out source, out amount);
    }

    private static bool TryHurt(World.World world, int x, int y, int z, ContactPlace place, ulong tick, out DamageSource source, out float amount)
    {
        source = default;
        amount = 0;
        if (!world.TryGetBlock(x, y, z, out var block) || Blocks.ContactOf(block) is not { } contact || contact.Place != place || !contact.HurtsOn(tick))
            return false;
        source = contact.Cause == ContactCause.Fire ? DamageSource.Fire : DamageSource.Contact;
        amount = contact.Damage;
        return true;
    }

    /// <summary>One tick for a body that has <paramref name="remaining"/> ticks of burning: the new time and whether it takes its damage now.</summary>
    public static int Step(int remaining, int contact, ulong tick, out bool hurt)
    {
        if (contact == Extinguish) remaining = 0;
        else if (contact > remaining) remaining = contact;

        hurt = remaining > 0 && tick % DamageIntervalTicks == 0;
        return remaining > 0 ? remaining - 1 : 0;
    }
}
