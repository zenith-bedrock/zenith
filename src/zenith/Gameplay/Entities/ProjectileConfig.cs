using Zenith.Ecs;
using Zenith.Gameplay.Policy;
using Zenith.Gameplay.Ports;
using Zenith.Gameplay.Survival;
using Zenith.Player;
using Zenith.Rulebook;
using Zenith.World;

namespace Zenith.Gameplay.Entities;

/// <summary>BDS <c>impact_damage</c> range on a projectile, with an optional <c>hard_arrow</c>-style ceiling on Hard difficulty.</summary>
readonly record struct ImpactDamageRange(int Min, int Max, int? HardMax = null)
{
    public static ImpactDamageRange Arrow => new(ProjectileSystem.MinDamage, ProjectileSystem.MaxDamage, ProjectileSystem.HardMaxDamage);

    public int Roll(Difficulty difficulty, Random random) =>
        random.Next(Min, (difficulty == Difficulty.Hard && HardMax is { } hard ? hard : Max) + 1);
}

/// <summary>Impact context handed to <see cref="ProjectileConfig.OnHit"/> when a projectile strikes an actor, a player, or a solid block.</summary>
readonly record struct ProjectileHit(
    long OwnerRuntimeId,
    float X,
    float Y,
    float Z,
    float VelocityX,
    float VelocityY,
    float VelocityZ,
    EntityId? HitActor,
    Player.Player? HitPlayer,
    (int X, int Y, int Z)? HitBlock,
    ulong CurrentTick,
    IReadOnlyList<Player.Player> Online,
    bool OnFire = false,
    PotionDefinition? Potion = null);

/// <summary>
/// Told about every block a projectile hits, with the projectile's state (ADR §189): where a burning arrow lights a campfire, a target
/// block answers, a chorus flower breaks. Registered once at composition; each handler decides from the block whether it cares.
/// </summary>
interface IProjectileBlockHit
{
    void OnBlockHit(in ProjectileHit hit, int blockRuntimeId);
}

/// <summary>
/// Copyable projectile behaviour definition (plan 005 phase G, after Dragonfly's <c>ProjectileBehaviourConfig</c> and BDS's
/// <c>minecraft:projectile</c> fields: <c>power</c>, <c>gravity</c>, <c>impact_damage</c>, <c>hit_sound</c>, <c>on_hit</c>).
/// </summary>
readonly record struct ProjectileConfig
{
    public ProjectileKind Kind { get; init; }
    public float Power { get; init; }
    public float Gravity { get; init; }

    /// <summary>Speed lost a tick: 1 − the pack's <c>inertia</c>, 0.99 by default (Falcon's ProjectileComponent), so 0.01.</summary>
    public float Drag { get; init; }

    /// <summary>Degrees added to the thrower's pitch (the pack's <c>angle_offset</c>): a thrown potion leaves 20 degrees higher.</summary>
    public float AngleOffset { get; init; }

    /// <summary>The pack's <c>uncertainty_base</c> and <c>uncertainty_multiplier</c>: a mob's shot spreads less on a harder difficulty.</summary>
    public float UncertaintyBase { get; init; }
    public float UncertaintyMultiplier { get; init; }

    /// <summary>The pack's default inertia (0.99), as a drag.</summary>
    public const float DefaultDrag = 0.01f;
    public int MaxLifetimeTicks { get; init; }
    public ImpactDamageRange? ImpactDamage { get; init; }
    public SoundCue? HitSound { get; init; }
    public Action<ProjectileHit>? OnHit { get; init; }

    /// <summary>Launched alight (a bow with Flame, ADR §189).</summary>
    public bool LaunchOnFire { get; init; }

    /// <summary>The potion this projectile carries, as data (ADR §193): a tipped arrow's, a splash or lingering bottle's.</summary>
    public PotionDefinition? Potion { get; init; }

    /// <summary>Ticks a body this projectile hits while burning is set alight for (vanilla: five seconds).</summary>
    public const int HitIgniteTicks = 100;

    /// <summary>A mob's arrow: the pack's <c>minecraft:mob_arrow</c> group (power 1.6, gravity 0.05, uncertainty 16 − 4 a difficulty level, ADR §221).</summary>
    public static ProjectileConfig Arrow => new()
    {
        Kind = ProjectileKind.Arrow,
        Power = 1.6f,
        Gravity = ProjectileSystem.GravityPerTick,
        Drag = DefaultDrag,
        UncertaintyBase = 16f,
        UncertaintyMultiplier = 4f,
        MaxLifetimeTicks = ProjectileSystem.DefaultLifetimeTicks,
        ImpactDamage = ImpactDamageRange.Arrow,
    };

    /// <summary>The pack's snowball: power 1.5, gravity 0.03 (ADR §221).</summary>
    public static ProjectileConfig Snowball => new()
    {
        Kind = ProjectileKind.Snowball,
        Power = 1.5f,
        Gravity = 0.03f,
        Drag = DefaultDrag,
        MaxLifetimeTicks = ProjectileSystem.DefaultLifetimeTicks,
    };

    /// <summary>An arrow tipped with <paramref name="potion"/>; <paramref name="onHit"/> is the one shared handler that applies it (<see cref="PotionImpact"/>).</summary>
    public static ProjectileConfig TippedArrow(PotionDefinition potion, Action<ProjectileHit> onHit) =>
        Arrow with { Potion = potion, OnHit = onHit };

    public static ProjectileConfig SplashPotion(PotionDefinition potion, Action<ProjectileHit> onHit) => SplashPotion(onHit) with { Potion = potion };

    public static ProjectileConfig SplashPotion(Action<ProjectileHit> onHit) => new()
    {
        Kind = ProjectileKind.SplashPotion,
        Power = 0.5f,
        Gravity = 0.05f,
        Drag = DefaultDrag,
        AngleOffset = -20f, // the pack's angle_offset (ADR §221)
        MaxLifetimeTicks = ProjectileSystem.DefaultLifetimeTicks,
        HitSound = SoundCue.GlassBreak,
        OnHit = onHit,
    };

    public static ProjectileConfig LingeringPotion(PotionDefinition potion, Action<ProjectileHit> onHit) => LingeringPotion(onHit) with { Potion = potion };

    public static ProjectileConfig LingeringPotion(Action<ProjectileHit> onHit) => new()
    {
        Kind = ProjectileKind.LingeringPotion,
        Power = 0.5f,
        Gravity = 0.05f,
        Drag = DefaultDrag,
        AngleOffset = -20f, // the pack's angle_offset (ADR §221)
        MaxLifetimeTicks = ProjectileSystem.DefaultLifetimeTicks,
        HitSound = SoundCue.GlassBreak,
        OnHit = onHit,
    };
}

/// <summary>
/// Shared <c>on_hit</c> helpers for thrown potions (<c>thrown_potion_effect</c> and <c>douse_fire</c> in BDS <c>splash_potion.json</c> /
/// <c>lingering_potion.json</c>, matching Dragonfly's <c>splashable.go</c> 8.25×4.25×8.25 box and <c>1 - dist/4</c> falloff).
/// </summary>
static class PotionSplash
{
    public const float MaxDistance = 4f;
    private const float BoxHorizontal = 4.125f;
    private const float BoxVertical = 2.125f;
    private const int MinimumSplashDurationTicks = 20;

    public static void ApplyEffects(
        in ProjectileHit hit,
        IReadOnlyList<EffectSpec> effects,
        PlayerManager players,
        EntityRuntime stores,
        LivingBodies? bodies,
        float durationMultiplier = 1f)
    {
        if (effects.Count == 0) return;

        foreach (var player in hit.Online)
        {
            if (!player.IsInGame || player.IsDead) continue;
            if (!TryMeasurePotency(hit.X, hit.Y, hit.Z, player.PositionX, player.PositionY, player.PositionZ, hit.HitPlayer == player, out var potency))
                continue;

            foreach (var spec in effects)
            {
                if (EffectTable.Default.Of(spec.Type).Instant is not null)
                {
                    EffectSystem.Give(player, players, spec.Type, spec.Amplifier, 0, hit.CurrentTick, hit.Online, potency);
                    continue;
                }

                var duration = (int)(spec.DurationTicks * durationMultiplier * potency);
                if (duration >= MinimumSplashDurationTicks)
                    EffectSystem.Give(player, players, spec.Type, spec.Amplifier, duration, hit.CurrentTick, hit.Online);
            }
        }

        if (bodies is null) return;
        foreach (var id in stores.Actors.Near(hit.X, hit.Z, BoxHorizontal + 1f, hit.CurrentTick))
        {
            if (stores.Corpses.Has(id) || !stores.Positions.TryGet(id, out var pos)) continue;
            var direct = hit.HitActor is { } hitId && hitId.Equals(id);
            if (!TryMeasurePotency(hit.X, hit.Y, hit.Z, pos.X, pos.Y, pos.Z, direct, out var potency))
                continue;

            foreach (var spec in effects)
            {
                if (EffectTable.Default.Of(spec.Type).Instant is not null)
                {
                    EffectSystem.Give(bodies.Mob(id), spec.Type, spec.Amplifier, 0, hit.CurrentTick, hit.Online, potency);
                    continue;
                }

                var duration = (int)(spec.DurationTicks * durationMultiplier * potency);
                if (duration >= MinimumSplashDurationTicks)
                    EffectSystem.Give(bodies.Mob(id), spec.Type, spec.Amplifier, duration, hit.CurrentTick, hit.Online);
            }
        }
    }

    public static void DouseFire(
        in ProjectileHit hit,
        World.World world,
        EnvironmentChangePolicies policies,
        LivingBodies bodies)
    {
        var stores = bodies.Stores;
        var center = hit.HitBlock ?? ((int)MathF.Floor(hit.X), (int)MathF.Floor(hit.Y), (int)MathF.Floor(hit.Z));
        List<(int X, int Y, int Z, int BlockRuntimeId)>? extinguished = null;

        TryExtinguishCell(world, policies, hit.CurrentTick, center.X, center.Y, center.Z, ref extinguished);
        TryExtinguishCell(world, policies, hit.CurrentTick, center.X, center.Y + 1, center.Z, ref extinguished);
        foreach (var (dx, dy, dz) in BlockFaces.Neighbours)
        {
            if (dy != 0) continue;
            TryExtinguishCell(world, policies, hit.CurrentTick, center.X + dx, center.Y, center.Z + dz, ref extinguished);
            TryExtinguishCell(world, policies, hit.CurrentTick, center.X + dx, center.Y + 1, center.Z + dz, ref extinguished);
        }

        if (extinguished is { Count: > 0 })
        {
            foreach (var peer in hit.Online)
                if (peer.IsInGame) peer.Client.World.PublishUpdateBlocks(extinguished);
        }

        foreach (var player in hit.Online)
        {
            if (!player.IsInGame || player.IsDead) continue;
            if (WithinSplashBox(hit.X, hit.Y, hit.Z, player.PositionX, player.PositionY, player.PositionZ))
                HazardSystem.Extinguish(bodies.Player(player), hit.Online);
        }

        foreach (var id in stores.Actors.Near(hit.X, hit.Z, BoxHorizontal + 1f, hit.CurrentTick))
        {
            if (stores.Corpses.Has(id) || !stores.Positions.TryGet(id, out var pos)) continue;
            if (WithinSplashBox(hit.X, hit.Y, hit.Z, pos.X, pos.Y, pos.Z))
                HazardSystem.Extinguish(bodies.Mob(id), hit.Online);
        }
    }

    private static void TryExtinguishCell(
        World.World world,
        EnvironmentChangePolicies policies,
        ulong tick,
        int x,
        int y,
        int z,
        ref List<(int X, int Y, int Z, int BlockRuntimeId)>? changes)
    {
        if (!world.TryGetBlock(x, y, z, out var id)) return;
        // Water puts out fire and a lit campfire (which keeps its food, uncooked, ADR §188).
        var after = Blocks.IsFire(id) ? Blocks.Air
            : Zenith.Gameplay.Inventory.CampfireType.IsLit(id) ? Zenith.Gameplay.Inventory.CampfireType.WithExtinguished(id, true)
            : id;
        if (after == id) return;
        if (!policies.Allows(EnvironmentCause.FluidFlow, tick, x, y, z, id, after)) return;
        if (world.TrySetBlock(x, y, z, after))
            (changes ??= []).Add((x, y, z, after));
    }

    private static bool WithinSplashBox(float sx, float sy, float sz, float ex, float ey, float ez) =>
        MathF.Abs(ex - sx) <= BoxHorizontal &&
        MathF.Abs(ez - sz) <= BoxHorizontal &&
        ey - sy >= -BoxVertical - 1.8f &&
        ey - sy <= BoxVertical;

    private static bool TryMeasurePotency(
        float sx, float sy, float sz, float ex, float ey, float ez, bool directHit, out float potency)
    {
        potency = 0f;
        if (directHit)
        {
            potency = 1f;
            return true;
        }

        if (!WithinSplashBox(sx, sy, sz, ex, ey, ez)) return false;
        var dx = ex - sx;
        var dy = ey - sy;
        var dz = ez - sz;
        var distance = MathF.Sqrt(dx * dx + dy * dy + dz * dz);
        if (distance > MaxDistance) return false;

        potency = 1f - distance / MaxDistance;
        return potency > 0f;
    }
}
