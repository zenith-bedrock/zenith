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
class SkeletonSystem : ISpecies
{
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
    /// <summary>The pack's movement and ranged_attack keep-distance (ADR §229).</summary>
    private readonly MobChase _chase;
    private readonly ActorReplication _replication;
    private readonly List<EntityId> _tickScratch = []; // Reused per tick — see ZombieSystem's identical field for why.
    private readonly Random _random;

    public SkeletonSystem(
        World.World world, PlayerManager players, EntityRuntime stores, ProjectileSystem projectiles, ItemPalette itemPalette, Random? random = null,
        PathFinder? paths = null)
        : this(MobDefinitions.Skeleton, world, players, stores, projectiles, itemPalette, random, paths)
    {
    }

    /// <summary>A species that is a skeleton in all but its data (the stray, ADR §234).</summary>
    protected SkeletonSystem(
        MobDefinition definition, World.World world, PlayerManager players, EntityRuntime stores, ProjectileSystem projectiles, ItemPalette itemPalette,
        Random? random, PathFinder? paths)
    {
        _world = world;
        _random = random ?? new Random();
        _players = players;
        _stores = stores;
        _mob = new MobCore(definition, world, players, stores, itemPalette, random: random);
        _replication = _mob.Replication;
        _body = _mob.CreateBody();
        _targets = _mob.CreateTargetSelector(_body);
        _chase = _mob.CreateChase(_body, paths);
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
            MaintainRange(id, target, clock);
            _chase.ApplyGravity(id, clock);
            ReconcileViewers(id, online);
            TryRangedAttack(id, target, clock, online);
        }

        _replication.Prune(_skeletons.Entities, online);
        _replication.ReplicateMoves(_skeletons.Entities, online);
    }

    /// <summary>
    /// The pack's <c>ranged_attack</c> movement, as Falcon's <c>RangedAttackGoal</c> moves (ADR §229): count the ticks the target has
    /// been in sight (sight resets the count, and so does losing the target), then back away, follow or stand facing it
    /// (<see cref="MobChase.Ranged"/>). The skeleton's attack_range min is 0, so it never backs away; it follows a target beyond 15 blocks
    /// or seen for less than a second, and stands otherwise.
    /// </summary>
    private void MaintainRange(EntityId id, Player.Player? target, GameClock clock)
    {
        ref var state = ref _skeletons.GetRef(id);
        if (target is null || !_stores.Positions.TryGet(id, out var pos))
        {
            state.SeenTicks = 0;
            _chase.Stop(id);
            return;
        }

        state.SeenTicks = _body.CanSee(pos, _mob.EyeHeight, target) ? state.SeenTicks + 1 : 0;
        _chase.Ranged(id, pos, target, Ranged, state.SeenTicks, clock);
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
        // Falcon's _tickBurst shoots only beyond the attack's minimum radius (0 for the skeleton, ADR §229).
        if (distanceSquared < Ranged.RangeMin * Ranged.RangeMin || horizontal < 0.001f) return;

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
    internal EntityId SpawnSkeleton(float x, float y, float z) => Spawn(x, y, z);

    public int Count => _skeletons.Count;

    public EntityId Spawn(float x, float y, float z, bool baby = false)
    {
        var id = _mob.Spawn(x, y, z, baby);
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
