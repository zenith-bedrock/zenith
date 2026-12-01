using Zenith.Ecs;
using Zenith.Gameplay.Entities;
using Zenith.Gameplay.Filters;
using Zenith.Gameplay.Runtime;
using Zenith.World;

namespace Zenith.Gameplay.Survival;

/// <summary>
/// What the world does to every living body, players and mobs alike (ADR §171, §189, §191), each tick:
/// <list type="bullet">
/// <item>fire and lava set a body alight, water and powder snow put it out, and the flames hurt once a second (<see cref="Burning"/>); an
/// undead mob without headgear catches fire in daylight;</item>
/// <item>a block's contact deals its damage (a campfire, a soul campfire);</item>
/// <item>powder snow builds a chill that hurts at full freeze, unless the body is alight or (a player) wears leather (<see cref="Freezing"/>);</item>
/// <item>lava hurts every tick the damage window allows;</item>
/// <item>a head under water runs the breath down and drowns the body when it is spent (<see cref="Breathing"/>).</item>
/// </list>
/// Creative players and aquatic species are untouched; a body immune to fire is never alight. Sole writer of every body's burning, freezing
/// and breath; <see cref="Ignite"/> and <see cref="Extinguish"/> serve lightning, burning projectiles and water splashes.
/// </summary>
[GameSystem("hazard")]
sealed class HazardSystem(
    LivingBodies bodies,
    World.World world,
    ItemPalette items,
    Func<EntityId, bool>? isAquatic = null,
    Func<EntityId, bool>? isUndead = null,
    EntityRules? rules = null,
    Func<EntityId, Zenith.Gameplay.Entities.BreathProfile?>? breathOf = null) : IGameSystem
{
    public const float LavaDamage = 4f;

    /// <summary>How often an undead mob is checked for standing in the sun.</summary>
    private const int SunCheckEvery = 10;

    /// <summary>How often the owner's client is told its breath, at the least change that matters.</summary>
    private const int AirReportEvery = 10;

    private readonly Filter _burnsInDaylight = (rules ?? EntityRules.Default).BurnsInDaylight;
    private readonly List<EntityId> _mobs = [];

    public void Tick(GameClock clock, IReadOnlyList<Player.Player> online)
    {
        foreach (var player in online)
        {
            if (!player.IsInGame || player.IsDead) continue;
            Step(bodies.Player(player), sunlit: false, clock, online);
            ReportAir(player);
        }

        _mobs.Clear();
        foreach (var id in Query.With(bodies.Stores.Health, bodies.Stores.Positions)) _mobs.Add(id);
        foreach (var id in _mobs)
        {
            if (bodies.Stores.Corpses.Has(id)) continue;
            var mob = bodies.Mob(id);
            if (isAquatic?.Invoke(id) == true)
            {
                // An aquatic species lives in water: no hazard touches it, and flames from a strike go out at once.
                Extinguish(mob, online);
                continue;
            }

            var sunlit = isUndead is not null && clock.CurrentTick % SunCheckEvery == 0 && isUndead(id) && !bodies.Stores.Headgear.Has(id) &&
                         InSun(mob, clock.WorldTime);
            Step(mob, sunlit, clock, online);
        }
    }

    /// <summary>One tick of every hazard for one body, in a fixed order; a body that dies on the way takes nothing more.</summary>
    private void Step(Living body, bool sunlit, GameClock clock, IReadOnlyList<Player.Player> online)
    {
        var tick = clock.CurrentTick;
        if (body.IsCreative)
        {
            Calm(body, online);
            return;
        }

        Burn(body, sunlit, tick, online);
        if (!body.IsAlive) return;

        if (Burning.TryContactDamage(WorldOf(body), body.Feet.X, body.Feet.Y, body.Feet.Z, tick, out var contactSource, out var contactDamage))
        {
            body.Damage(contactSource, contactDamage, tick, online);
            if (!body.IsAlive) return;
        }

        Freeze(body, tick, online);
        if (!body.IsAlive) return;

        if (body.FluidAt(WorldOf(body), head: false) == FluidType.Lava && body.Body is { } lavaBody && !EffectRules.ImmuneToFire(lavaBody))
        {
            body.Damage(DamageSource.Lava, LavaDamage, tick, online);
            if (!body.IsAlive) return;
        }

        Breathe(body, tick, online);
    }

    /// <summary>The world a body stands in: a player's own dimension, a mob's the overworld (ADR §301).</summary>
    private World.World WorldOf(Living body) => body.AsPlayer?.World ?? world;

    /// <summary>A Creative player: not alight, thawed, full breath.</summary>
    private static void Calm(Living body, IReadOnlyList<Player.Player> online)
    {
        if (body.BurnTicks > 0)
        {
            body.SetBurnTicks(0);
            body.TellBurning(online);
        }
        if (body.TicksFrozen > 0)
        {
            body.SetTicksFrozen(0);
            body.TellFreezing(Freezing.StrengthOf(0), online);
        }
        body.SetAirSupply(Breathing.MaxAirSupply);
    }

    private void Burn(Living body, bool sunlit, ulong tick, IReadOnlyList<Player.Player> online)
    {
        var before = body.BurnTicks;
        int remaining;
        var hurt = false;
        if (body.Body is { } b && EffectRules.ImmuneToFire(b))
            remaining = 0;
        else
        {
            var (x, y, z) = body.Feet;
            var contact = Burning.ContactAt(WorldOf(body), x, y, z, alight: before > 0);
            if (contact == 0 && sunlit) contact = Burning.FireIgniteTicks;
            if (before == 0 && contact <= 0) return;
            remaining = Burning.Step(before, contact, tick, out hurt);
        }

        body.SetBurnTicks(remaining);
        if (hurt) body.Damage(DamageSource.Fire, Burning.Damage, tick, online);
        if ((before > 0) != (remaining > 0)) body.TellBurning(online);
    }

    private void Freeze(Living body, ulong tick, IReadOnlyList<Player.Player> online)
    {
        var before = body.TicksFrozen;
        int next;
        var hurt = false;
        if (body.BurnTicks > 0)
            next = 0;
        else
        {
            var (x, y, z) = body.Feet;
            var inSnow = Freezing.InPowderSnowAt(WorldOf(body), x, y, z);
            if (!inSnow && before == 0) return;
            var immune = body.AsPlayer is { } player && ArmorItems.WearsAnyLeather(items, player.Inventory);
            next = Freezing.Step(before, inSnow, immune, tick, out hurt);
        }

        body.SetTicksFrozen(next);
        if (hurt) body.Damage(DamageSource.Freezing, Freezing.Damage, tick, online);
        if (before != next) body.TellFreezing(Freezing.StrengthOf(next), online);
    }

    /// <summary>
    /// One tick of breath (ADR §220). What a body breathes is its species' pack <c>minecraft:breathable</c> (a player breathes air): a
    /// zombie or a skeleton breathes water too and never drowns, and a species without the component (the iron golem) does not breathe.
    /// Water Breathing lets anyone breathe under water.
    /// </summary>
    private void Breathe(Living body, ulong tick, IReadOnlyList<Player.Player> online)
    {
        var breath = body.IsPlayer || breathOf is null ? Zenith.Gameplay.Entities.BreathProfile.Default : breathOf(body.AsMob);
        if (breath is null) return;

        var underwater = body.FluidAt(WorldOf(body), head: true) == FluidType.Water;
        var breathing = underwater
            ? breath.BreathesWater || (body.Body is { } b && b.Effects.LevelOf(EffectType.WaterBreathing) > 0)
            : breath.BreathesAir;
        var before = body.AirSupply;
        var maxAir = breath.TotalSupplyTicks;
        if (breathing && before >= maxAir) return; // nothing to breathe back in
        body.SetAirSupply(Breathing.Breathe(before, breathing, maxAir, out var drowning));
        if (drowning) body.Damage(DamageSource.Drown, Breathing.DrownDamage, tick, online);
    }

    /// <summary>A player's own client is told its breath when it moved enough to matter, or crossed full.</summary>
    private static void ReportAir(Player.Player player)
    {
        var told = player.Replicated.AirSupply;
        var air = player.AirSupply;
        var atEdge = (air == Breathing.MaxAirSupply) != (told == Breathing.MaxAirSupply);
        if (!atEdge && Math.Abs(air - told) < AirReportEvery) return;
        player.Replicated.AirSupply = air;
        player.Client.Entity.SendAirSupply((ulong)player.RuntimeId, (short)Math.Max(air, 0), Breathing.MaxAirSupply);
    }

    private bool InSun(Living mob, int worldTime)
    {
        var (x, y, z) = mob.Feet;
        return _burnsInDaylight.Matches(new FilterContext(world, (int)MathF.Floor(x), (int)MathF.Floor(y + .5f), (int)MathF.Floor(z), worldTime));
    }

    /// <summary>Ticks of burning left on a mob (0 when it is not alight).</summary>
    public int BurnTicksOf(EntityId id) => bodies.Mob(id).BurnTicks;

    /// <summary>Ticks of freezing built up on a mob (0 when thawed).</summary>
    public int TicksFrozenOf(EntityId id) => bodies.Mob(id).TicksFrozen;

    /// <summary>
    /// Sets a body alight for at least <paramref name="ticks"/> (lightning, a burning arrow). Creative players and bodies immune to fire are
    /// spared, as are aquatic species when the caller says so.
    /// </summary>
    public static void Ignite(Living body, int ticks, IReadOnlyList<Player.Player> online)
    {
        if (ticks <= 0 || !body.IsAlive || body.IsCreative || body.Body is not { } b || EffectRules.ImmuneToFire(b)) return;
        var before = body.BurnTicks;
        if (ticks <= before) return;
        body.SetBurnTicks(ticks);
        if (before == 0) body.TellBurning(online);
    }

    /// <summary>Puts a burning body out (a splashed water bottle).</summary>
    public static void Extinguish(Living body, IReadOnlyList<Player.Player> online)
    {
        if (body.BurnTicks <= 0) return;
        body.SetBurnTicks(0);
        body.TellBurning(online);
    }
}
