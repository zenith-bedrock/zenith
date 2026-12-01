using Zenith.Gameplay.Ports;
using Zenith.Ecs;
using Zenith.Gameplay.Runtime;
using Zenith.Player;
using Zenith.World;

using Zenith.Gameplay.Survival;
namespace Zenith.Gameplay.Entities;

/// <summary>
/// Phase XXII — fifth ECS-authoritative actor, and the first ranged one. Position/Health/
/// ActorIdentity/DespawnTracking live in <see cref="EntityRuntime"/>'s shared component stores;
/// only <see cref="SkeletonState"/> (shot cooldown, chosen target) is feature-specific and owned here. Skeleton
/// still owns range/target decisions; <see cref="ProjectileSystem"/> remains the sole projectile
/// lifecycle owner — this system only calls <see cref="ProjectileSystem.TrySpawnFromActor"/>, same
/// call it made before migration, now with an ECS-derived owner id instead of a concrete
/// <c>Skeleton.EntityId</c>. This is the ECS-to-ECS composition the ECS foundation was meant to
/// make possible: no <c>SkeletonProjectileComponent</c>, no ability-framework — a direct call
/// between two systems, exactly as narrow as it was before migration.
/// </summary>
[GameSystem("skeleton")]
sealed class SkeletonSystem : ISpecies
{
    private const float SpawnDistance = 10f;
    private const float MinimumRange = 5f;
    /// <summary>
    /// Phase XXIII — spacing-maintenance thresholds. Skeleton previously never moved at all after
    /// spawn (identified as a real gap: "Skeleton should not behave like Zombie that fires
    /// projectiles" — spacing is part of its identity). No live-client measurement backs these exact
    /// distances (MEDIUM/LOW confidence, see docs/entity-fidelity.md) — they establish the mechanism
    /// (retreat when too close, approach when too far, hold and track otherwise), not a tuned value.
    /// </summary>
    private const float RetreatBelowRange = MinimumRange;
    private const float ApproachAboveRange = MinimumRange * 2f;
    private const float MovePerTick = 0.07f; // Slower than Zombie's chase (0.08) — repositioning, not pursuit.
    private const float AttackDamage = 4f;

    /// <summary>The pack's <c>behavior.ranged_attack</c>, from <c>mobs.json</c> (ADR §221, §224).</summary>
    private RangedAttackProfile Ranged => _mob.Definition.Ranged
        ?? throw new InvalidDataException("The skeleton's mobs.json row has no rangedAttack.");
    private const float DespawnRadius = 64f;

    private readonly World.World _world;
    private readonly PlayerManager _players;
    private readonly EntityRuntime _stores;
    private readonly ComponentStore<SkeletonState> _skeletons;
    private readonly ProjectileSystem _projectiles;
    private readonly MobCore _mob;
    private readonly GroundMobBody _body;
    /// <summary>The pack's nearest_attackable_target (ADR §228).</summary>
    private readonly MobTargetSelector _targets;
    private readonly ActorReplication _replication;
    private readonly List<EntityId> _tickScratch = []; // Reused per tick — see ZombieSystem's identical field for why.
    private readonly Random _random;

    public SkeletonSystem(World.World world, PlayerManager players, EntityRuntime stores, ProjectileSystem projectiles, ItemPalette itemPalette, Random? random = null)
    {
        _world = world;
        _random = random ?? new Random();
        _players = players;
        _stores = stores;
        _mob = new MobCore(MobDefinitions.Skeleton, world, players, stores, itemPalette, random: random);
        _replication = _mob.Replication;
        _body = new GroundMobBody(world, stores);
        _targets = _mob.CreateTargetSelector(_body);
        _skeletons = new ComponentStore<SkeletonState>(stores.Entities);
        _projectiles = projectiles;
    }

    internal IReadOnlyList<EntityId> Skeletons => _skeletons.Entities;
    internal EntityRuntime Stores => _stores;
    internal ComponentStore<SkeletonState> SkeletonStates => _skeletons;

    /// <summary>Cross-species dispatch seam (Phase XXI/XXII) — "is this ECS entity a skeleton," nothing more.</summary>
    public bool Owns(EntityId id) => _skeletons.Has(id);

    public MobDefinition Definition => _mob.Definition;

    public IReadOnlySet<string> HandledEvents => SpeciesChecks.NoEvents;
    internal long ReplicatedSpawnCount => _replication.SpawnCount;
    internal long ReplicatedMoveCount => _replication.MoveCount;
    internal long ReplicatedRemovalCount => _replication.RemovalCount;
    internal long DespawnCount => _replication.DespawnCount;

    public void Tick(GameClock clock, IReadOnlyList<Player.Player> online)
    {
        _replication.BeginTick(online);
        _tickScratch.Clear();
        _tickScratch.AddRange(_skeletons.Entities);

        foreach (var id in _tickScratch)
        {
            if (!_stores.Entities.IsAlive(id)) continue;
            if (TryDespawn(id, clock, online)) continue;
            ApplyPlayerAttacks(id, online, clock.CurrentTick);
            if (!_stores.Entities.IsAlive(id)) continue;

            var target = FindTarget(id, online);
            MaintainRange(id, target);
            _body.ApplyGravity(id);
            ReconcileViewers(id, online);
            TryRangedAttack(id, target, clock, online);
        }

        _replication.Prune(_skeletons.Entities, online);
        _replication.ReplicateMoves(_skeletons.Entities, online);
    }

    /// <summary>
    /// Phase XXIII — spacing-maintenance: always tracks the target's direction with the head/body
    /// yaw (even when holding position), retreats if the target closes inside
    /// <see cref="RetreatBelowRange"/>, approaches if it's beyond <see cref="ApproachAboveRange"/>,
    /// otherwise holds. This is what makes Skeleton a ranged mob rather than "a Zombie that fires
    /// projectiles" — see the type doc comment.
    /// </summary>
    private void MaintainRange(EntityId id, Player.Player? target)
    {
        if (target is null) return;
        if (!_stores.Positions.TryGet(id, out var pos)) return;

        var dx = target.PositionX - pos.X;
        var dz = target.PositionZ - pos.Z;
        var distanceSquared = dx * dx + dz * dz;
        if (distanceSquared <= 0.0001f) return;
        var distance = MathF.Sqrt(distanceSquared);

        var desiredYaw = LookMath.YawTowards(dx, dz);
        ref var p = ref _stores.Positions.GetRef(id);
        p.Yaw = LookMath.MoveYawTowards(p.Yaw, desiredYaw, LookMath.DefaultMaxTurnDegreesPerTick);

        if (distance < RetreatBelowRange)
        {
            var step = MathF.Min(MovePerTick, RetreatBelowRange - distance);
            _body.TryMove(id, pos.X - dx / distance * step, pos.Z - dz / distance * step);
        }
        else if (distance > ApproachAboveRange)
        {
            var step = MathF.Min(MovePerTick, distance - ApproachAboveRange);
            _body.TryMove(id, pos.X + dx / distance * step, pos.Z + dz / distance * step);
        }
    }

    /// <summary>
    /// Range/cooldown-gated shot: the same decision shape as Zombie's/Spider's <c>TryAttackPlayer</c>
    /// — extracted here to match that sibling naming/structure instead of living inline in <see
    /// cref="Tick"/>'s loop body.
    /// </summary>
    private void TryRangedAttack(EntityId id, Player.Player? target, GameClock clock, IReadOnlyList<Player.Player> online)
    {
        if (target is null) return;
        if (!_stores.Positions.TryGet(id, out var pos)) return;
        if (!_skeletons.TryGet(id, out var state) || state.NextShotTick > clock.CurrentTick) return;

        if (!_stores.Identities.TryGet(id, out var identity)) return;
        var distanceSquared = GroundMobBody.DistanceSquared(pos, target);
        if (distanceSquared > Ranged.Range * Ranged.Range) return;
        // A kept target may be out of sight until it is forgotten (ADR §228); the skeleton shoots only at what it sees (ADR §216), as
        // Falcon's RangedAttackGoal fires only with the target in sight.
        if (!_body.CanSee(pos, _mob.EyeHeight, target)) return;

        // Falcon's MobShooter.shootAt with the pack's mob arrow (ADR §221): from the eyes (the anchor) less 0.1 (the offset), at the
        // target's middle, at the pitch that carries a 1.6 shot there under gravity, spread by the difficulty, and spawned a block ahead.
        var config = ProjectileConfig.Arrow;
        var originY = pos.Y + _mob.EyeHeight - 0.1f;
        var dx = target.PositionX - pos.X;
        var dy = target.PositionY + MobCore.PlayerHeight * 0.5f - originY;
        var dz = target.PositionZ - pos.Z;
        var horizontal = MathF.Sqrt(dx * dx + dz * dz);
        if (horizontal < MinimumRange || horizontal < 0.001f) return;

        var pitch = SkeletonAim.Pitch(horizontal, dy, config.Power, config.Gravity);
        var yaw = MathF.Atan2(dz, dx) * (180f / MathF.PI) - 90f;
        var (vx, vy, vz) = SkeletonAim.Direction(pitch, yaw);
        var spread = SkeletonAim.SpreadPerUncertainty *
                     MathF.Max(config.UncertaintyBase - (int)_world.Level.Difficulty.Value * config.UncertaintyMultiplier, 0f);
        vx += Gaussian() * spread;
        vy += Gaussian() * spread;
        vz += Gaussian() * spread;

        if (_projectiles.TrySpawn(config, identity.ActorUniqueId, pos.X + dx / horizontal, originY, pos.Z + dz / horizontal,
                vx * config.Power, vy * config.Power, vz * config.Power, online))
        {
            ref var trackedState = ref _skeletons.GetRef(id);
            var hard = _world.Level.Difficulty.Value == Zenith.Rulebook.Difficulty.Hard;
            trackedState.NextShotTick = clock.CurrentTick + (ulong)Ranged.IntervalTicks(MathF.Sqrt(distanceSquared), hard);
        }
    }

    private float Gaussian()
    {
        // Box–Muller: one standard normal draw from the system's random.
        var u1 = 1f - _random.NextSingle();
        var u2 = _random.NextSingle();
        return MathF.Sqrt(-2f * MathF.Log(u1)) * MathF.Cos(2f * MathF.PI * u2);
    }


    /// <summary>The feature-specific composition step every migrated actor needs on top of <see cref="EntityRuntime.CreateActor"/>.</summary>
    internal EntityId SpawnSkeleton(float x, float y, float z)
    {
        var id = _mob.Spawn(x, y, z);
        _skeletons.Set(id, new SkeletonState());
        return id;
    }

    /// <summary>No loot, no XP, no HealthState involved — a pure lifecycle removal, not a death.</summary>
    private bool TryDespawn(EntityId id, GameClock clock, IReadOnlyList<Player.Player> online) =>
        _replication.TryDespawn(id, clock, online, DespawnRadius);

    private Player.Player? FindTarget(EntityId id, IReadOnlyList<Player.Player> online) =>
        _stores.Positions.TryGet(id, out var pos) ? _targets.Select(pos, ref _skeletons.GetRef(id).Target, online) : null;

    private void ReconcileViewers(EntityId id, IReadOnlyList<Player.Player> online) =>
        _replication.Reconcile(id, online);

    private void ApplyPlayerAttacks(EntityId id, IReadOnlyList<Player.Player> online, ulong currentTick) =>
        _mob.ApplyPlayerAttacks(id, online, currentTick, TryApplyDamage);

    /// <summary>Concrete Skeleton health/removal operation shared by the Projectile vertical slice.</summary>
    public bool TryApplyDamage(EntityId id, DamageSource source, float amount, IReadOnlyList<Player.Player> online, ulong currentTick) =>
        _mob.TryApplyDamage(id, source, amount, online, currentTick);
}
