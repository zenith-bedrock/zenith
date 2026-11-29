using Zenith.Rulebook;
using Zenith.Ecs;
using Zenith.Gameplay.Runtime;
using Zenith.Player;
using Zenith.Gameplay.Ports;
using Zenith.World;

using Zenith.Gameplay.Survival;
namespace Zenith.Gameplay.Entities;

/// <summary>
/// Phase XXI — third ECS-authoritative actor, deliberately chosen to prove the ECS is not built
/// around damageable actors: a projectile has Position/Velocity/ActorIdentity but no
/// <see cref="HealthComponent"/> at all (it deals damage, never takes it), and its lifetime
/// (<see cref="ProjectileState.AgeTicks"/>) is unconditional pure age, not sharing
/// <see cref="DespawnTracking"/> with the visibility-reset family.
///
/// Also where the old <c>ProjectileSystem → ZombieStore</c> coupling (audited per the phase brief,
/// item 21) was replaced with a real cross-species hit query: <see cref="FindHitDamageableActor"/>
/// resolves candidates against <c>_actorSpatial</c>, a chunk-bucketed index rebuilt once per Tick
/// from <c>Query.With(stores.Health, stores.Positions)</c> — the driving store is Health,
/// deliberately, since only migrated damageable actors have one and projectiles don't, making it
/// the smaller set to iterate. Which system actually owns the hit entity and applies the damage is
/// resolved via <see cref="DamageDispatch"/> (Phase XXII) — a small registered-handler list, not a
/// hardcoded per-species chain. A global/generic spatial index was not warranted at Phase
/// XXI/XXII's actor counts; Phase XXVIII's own audit is what justified this local, single-consumer
/// <see cref="ChunkSpatialIndex{T}"/> use — see docs/history/phases/phase-xxi-ecs-foundation-findings.md,
/// docs/history/phases/phase-xxii-ecs-roster-consolidation-findings.md and
/// docs/history/phases/phase-xxviii-spatial-query-scaling-findings.md.
/// </summary>
[GameSystem("projectile")]
sealed class ProjectileSystem : IGameSystem
{
    private const float LaunchSpeed = 0.5f;
    private const float LaunchUpwardVelocity = 0.1f;

    /// <summary>
    /// Internal (not private) so ranged shooters — currently only <see cref="SkeletonSystem"/> — can
    /// compute a launch arc that actually reaches the target instead of guessing a fixed vertical
    /// velocity. Phase XXIII-B fix: Skeleton previously launched with a flat +0.08 vertical velocity
    /// regardless of range; against this same per-tick gravity, the accumulated drop over the many
    /// ticks a real shot distance takes (e.g. ~22 ticks at 10 blocks) is several blocks — the arrow
    /// was hitting the ground and despawning well short of the player, read by a real client as "the
    /// snowball disappears before hitting me".
    ///
    /// Value corrected in the same pass's cross-reference review: was 0.03, but PocketMine's
    /// <c>Arrow::getInitialGravity()</c> (D:\Development\bedrock\pocketmine\src\entity\projectile\
    /// Arrow.php) returns 0.05 — matching vanilla. Symbolic (not hand-tuned) throughout this file and
    /// in SkeletonSystem's ballistic-arc formula, so this single constant fix keeps both consistent.
    /// </summary>
    internal const float GravityPerTick = 0.05f;
    private const float HitRadius = 0.55f;
    /// <summary>The arrow in the BDS pack hurts for 1 to 4, rolled per hit (plan 004 item 18); its <c>hard_arrow</c> group makes it 1 to 5 on Hard.</summary>
    internal const int MinDamage = 1;
    internal const int MaxDamage = 4;
    internal const int HardMaxDamage = 5;

    /// <summary>What an arrow does this hit: the difficulty is part of the arrow's own data in the pack, not a scale applied to the victim.</summary>
    internal static int RollDamage(Difficulty difficulty, Random random) =>
        random.Next(MinDamage, (difficulty == Difficulty.Hard ? HardMaxDamage : MaxDamage) + 1);
    internal const int DefaultLifetimeTicks = 80;

    private readonly World.World _world;
    private readonly PlayerManager _players;
    private readonly EntityRuntime _stores;
    private readonly ComponentStore<ProjectileState> _projectiles;
    private readonly DamageDispatch _damage;
    private readonly Random _random;
    private readonly PlayerSpatialIndex _playerSpatial;
    // Phase XXVIII — ECS damageable-actor candidates only (Health+Position), owned and rebuilt
    // once per Tick from the same Query.With(Health, Positions) this system already drove. Not
    // shared cross-system: no other current consumer needs "which damageable ECS actors are near
    // X/Z," so keeping this local avoids a cross-system ownership/ordering question a shared index
    // would raise for no proven benefit yet (see docs/history/phases/phase-xxviii-spatial-query-scaling-findings.md).
    private readonly ChunkSpatialIndex<EntityId> _actorSpatial = new();
    private readonly ActorReplication _replication;
    private readonly List<EntityId> _tickScratch = []; // Reused per tick — see ZombieSystem's identical field for why.
    private readonly List<IProjectileBlockHit> _blockHits = [];

    // How a burning projectile sets a mob it hits alight (ADR §189, §191); without the living bodies only players catch fire.
    private readonly LivingBodies? _bodies;

    /// <summary>Adds a handler told about every block a projectile hits (ADR §189); composition only.</summary>
    public void AddBlockHitHandler(IProjectileBlockHit handler) => _blockHits.Add(handler ?? throw new ArgumentNullException(nameof(handler)));

    public ProjectileSystem(World.World world, PlayerManager players, EntityRuntime stores, DamageDispatch damage, PlayerSpatialIndex playerSpatial, Random? random = null,
        LivingBodies? bodies = null)
    {
        _bodies = bodies;
        _random = random ?? new Random();
        _world = world;
        _players = players;
        _stores = stores;
        _projectiles = new ComponentStore<ProjectileState>(stores.Entities);
        _damage = damage;
        _playerSpatial = playerSpatial;
        // A projectile is announced with its velocity and wire kind, and has no health; everything else about showing it is the shared replication.
        _replication = new ActorReplication(stores, (entity, id, identity, pos) =>
        {
            if (!stores.Velocities.TryGet(id, out var vel)) throw new InvalidOperationException("A projectile without a Velocity cannot be announced.");
            var known = _projectiles.TryGet(id, out var s);
            var kind = known ? s.Config.Kind : ProjectileKind.Snowball;
            entity.SendAddProjectile(identity.ActorUniqueId, identity.ActorRuntimeId, pos.X, pos.Y, pos.Z, vel.X, vel.Y, vel.Z, kind);
            if (known && s.OnFire) entity.SendActorBurning(identity.ActorRuntimeId, true);
        });
    }

    internal IReadOnlyList<EntityId> Projectiles => _projectiles.Entities;
    internal EntityRuntime Stores => _stores;
    internal ComponentStore<ProjectileState> ProjectileStates => _projectiles;
    internal long ReplicatedSpawnCount => _replication.SpawnCount;
    internal long ReplicatedMoveCount => _replication.MoveCount;
    internal long ReplicatedMoveSkippedCount => _replication.MoveSkippedCount;
    internal long ReplicatedRemovalCount => _replication.RemovalCount;
    internal long RemovalCount { get; private set; }

    /// <summary>Spawns a projectile driven by <paramref name="config"/>; this system owns its flight, collision, impact callback, and removal.</summary>
    public bool TrySpawn(
        in ProjectileConfig config,
        long ownerRuntimeId,
        float x,
        float y,
        float z,
        float velocityX,
        float velocityY,
        float velocityZ,
        IReadOnlyList<Player.Player> online)
    {
        var actorUniqueId = _players.AllocateRuntimeId();
        var id = _stores.CreateActor(actorUniqueId, (ulong)actorUniqueId, x, y, z)
                 ?? throw new InvalidOperationException("Duplicate actor runtime id allocated for a new Projectile.");
        _stores.Velocities.Set(id, new Velocity { X = velocityX, Y = velocityY, Z = velocityZ });
        _projectiles.Set(id, new ProjectileState { OwnerRuntimeId = ownerRuntimeId, AgeTicks = 0, Config = config, OnFire = config.LaunchOnFire });
        _replication.ReconcileAll(id, online);
        return true;
    }

    /// <summary>Concrete gameplay spawn used by a ranged actor; defaults to <see cref="ProjectileConfig.Arrow"/>.</summary>
    public bool TrySpawnFromActor(long ownerRuntimeId, float x, float y, float z, float velocityX, float velocityY, float velocityZ,
        IReadOnlyList<Player.Player> online) =>
        TrySpawn(ProjectileConfig.Arrow, ownerRuntimeId, x, y, z, velocityX, velocityY, velocityZ, online);

    /// <summary>Launches a configured projectile along <paramref name="player"/>'s look vector at <see cref="ProjectileConfig.Power"/>.</summary>
    public bool LaunchFromPlayer(in ProjectileConfig config, Player.Player player, IReadOnlyList<Player.Player> online)
    {
        var yawRad = player.Yaw * (MathF.PI / 180f);
        var pitchRad = player.Pitch * (MathF.PI / 180f);
        var cosPitch = MathF.Cos(pitchRad);
        var vx = -MathF.Sin(yawRad) * cosPitch * config.Power;
        var vy = -MathF.Sin(pitchRad) * config.Power + LaunchUpwardVelocity;
        var vz = MathF.Cos(yawRad) * cosPitch * config.Power;
        return TrySpawn(config, player.RuntimeId, player.PositionX, player.PositionY + 1.52f, player.PositionZ, vx, vy, vz, online);
    }

    public void Tick(GameClock clock, IReadOnlyList<Player.Player> online)
    {
        _replication.BeginTick(online);
        SpawnFromPlayerInputs(online);

        // Rebuilt once per Tick, not per projectile: every projectile this tick shares the same
        // authoritative snapshot of "which ECS damageable actors occupy which chunk." A candidate
        // that dies to an earlier projectile in this same loop is still safely rejected below —
        // TryGet/Has re-checks live component presence at hit-test time, never trusts a cached
        // position/liveness from the bucket itself (see ChunkSpatialIndex's own doc comment).
        _actorSpatial.Clear();
        foreach (var candidateId in Query.With(_stores.Health, _stores.Positions))
        {
            _stores.Positions.TryGet(candidateId, out var candidatePos);
            _actorSpatial.Insert(candidateId, candidatePos.X, candidatePos.Z);
        }

        _tickScratch.Clear();
        _tickScratch.AddRange(_projectiles.Entities);

        foreach (var id in _tickScratch)
        {
            if (!_stores.Entities.IsAlive(id)) continue;
            _replication.Reconcile(id, online);
            Advance(id, online, clock.CurrentTick);
        }

        _replication.Prune(_projectiles.Entities, online);
        _replication.ReplicateMoves(_projectiles.Entities, online);
    }

    private void SpawnFromPlayerInputs(IReadOnlyList<Player.Player> online)
    {
        foreach (var player in online)
        {
            if (!player.IsInGame || player.IsDead || !player.Intents.TryConsumeProjectileIntent()) continue;
            var radians = player.Yaw * (MathF.PI / 180f);
            var velocityX = -MathF.Sin(radians) * LaunchSpeed;
            var velocityZ = MathF.Cos(radians) * LaunchSpeed;
            _ = TrySpawnFromActor(player.RuntimeId, player.PositionX, player.PositionY + 1.2f, player.PositionZ,
                velocityX, LaunchUpwardVelocity, velocityZ, online);
        }
    }

    private void Advance(EntityId id, IReadOnlyList<Player.Player> online, ulong currentTick)
    {
        if (!_stores.Positions.TryGet(id, out var pos)) return;
        if (!_stores.Velocities.TryGet(id, out var vel)) return;
        if (!_projectiles.TryGet(id, out var state)) return;

        var config = state.Config;
        var maxLifetime = config.MaxLifetimeTicks > 0 ? config.MaxLifetimeTicks : DefaultLifetimeTicks;
        var nextX = pos.X + vel.X;
        var nextY = pos.Y + vel.Y;
        var nextZ = pos.Z + vel.Z;
        var onFire = UpdateFire(id, ref state, nextX, nextY, nextZ, online);

        var hitActor = FindHitDamageableActor(nextX, nextY, nextZ, state.OwnerRuntimeId);
        if (hitActor is { } actorId)
        {
            if (config.ImpactDamage is { } range)
                TryDamageActor(actorId, DamageSource.Projectile(state.OwnerRuntimeId), range.Roll(_world.Level.Difficulty.Value, _random), online, currentTick);
            if (onFire && _bodies is not null) HazardSystem.Ignite(_bodies.Mob(actorId), ProjectileConfig.HitIgniteTicks, online);
            ConcludeImpact(config, new ProjectileHit(state.OwnerRuntimeId, nextX, nextY, nextZ, vel.X, vel.Y, vel.Z, actorId, null, null, currentTick, online, onFire));
            Remove(id, online);
            return;
        }

        var player = FindHitPlayer(state.OwnerRuntimeId, nextX, nextY, nextZ);
        if (player is not null)
        {
            if (config.ImpactDamage is { } range)
            {
                // Knockback direction follows the arrow's own flight, not the shooter's position —
                // matches vanilla (an arrow that curved under gravity still knocks the target the way
                // it was actually travelling at impact).
                PlayerDamage.ApplyCore(player, _players, DamageSource.Projectile(state.OwnerRuntimeId), range.Roll(_world.Level.Difficulty.Value, _random), currentTick, vel.X, vel.Z).Conclude(online);
            }
            if (onFire && !player.IsDead) HazardSystem.Ignite(Living.OfPlayer(player, _players), ProjectileConfig.HitIgniteTicks, online);
            ConcludeImpact(config, new ProjectileHit(state.OwnerRuntimeId, nextX, nextY, nextZ, vel.X, vel.Y, vel.Z, null, player, null, currentTick, online, onFire));
            Remove(id, online);
            return;
        }

        if (HitsWorld(nextX, nextY, nextZ))
        {
            var hitBlock = ((int)MathF.Floor(nextX), (int)MathF.Floor(nextY), (int)MathF.Floor(nextZ));
            var hit = new ProjectileHit(state.OwnerRuntimeId, nextX, nextY, nextZ, vel.X, vel.Y, vel.Z, null, null, hitBlock, currentTick, online, onFire);
            var block = _world.GetBlock(hitBlock.Item1, hitBlock.Item2, hitBlock.Item3);
            foreach (var handler in _blockHits) handler.OnBlockHit(hit, block);
            ConcludeImpact(config, hit);
            Remove(id, online);
            return;
        }

        ref var trackedState = ref _projectiles.GetRef(id);
        if (++trackedState.AgeTicks >= (ulong)maxLifetime)
        {
            Remove(id, online);
            return;
        }

        ref var p = ref _stores.Positions.GetRef(id);
        p.X = nextX;
        p.Y = nextY;
        p.Z = nextZ;
        ref var v = ref _stores.Velocities.GetRef(id);
        if (config.Drag > 0f)
        {
            var keep = 1f - config.Drag;
            v.X *= keep;
            v.Y *= keep;
            v.Z *= keep;
        }
        v.Y -= config.Gravity;
        _replication.Reconcile(id, online);
    }

    /// <summary>
    /// A projectile flying through fire or lava catches fire and one in water goes out (ADR §189); peers see the change. Returns whether it
    /// burns now.
    /// </summary>
    private bool UpdateFire(EntityId id, ref ProjectileState state, float x, float y, float z, IReadOnlyList<Player.Player> online)
    {
        var (bx, by, bz) = ((int)MathF.Floor(x), (int)MathF.Floor(y), (int)MathF.Floor(z));
        if (!_world.TryGetBlock(bx, by, bz, out var block)) return state.OnFire;
        var fluid = _world.FluidAt(bx, by, bz);
        var burning = fluid == FluidType.Water ? false
            : fluid == FluidType.Lava || Blocks.IsFire(block) ? true
            : state.OnFire;
        if (burning == state.OnFire) return burning;

        ref var tracked = ref _projectiles.GetRef(id);
        tracked.OnFire = burning;
        state.OnFire = burning;
        if (_stores.Identities.TryGet(id, out var identity))
            foreach (var peer in online)
                if (peer.IsInGame) peer.Client.Entity.SendActorBurning(identity.ActorRuntimeId, burning);
        return burning;
    }

    private static void ConcludeImpact(in ProjectileConfig config, in ProjectileHit hit)
    {
        if (config.HitSound is { } cue)
        {
            foreach (var peer in hit.Online)
                if (peer.IsInGame) peer.Client.World.SendSoundCue(cue, hit.X, hit.Y, hit.Z);
        }

        config.OnHit?.Invoke(hit);
    }

    /// <summary>
    /// Cross-species hit test: any ECS entity with both Health and Position is a candidate,
    /// regardless of which system spawned it — this is the generalization the ECS foundation was
    /// meant to make possible (see this class's doc comment). Health drives the query since it is
    /// the smaller set (projectiles themselves, and any future non-damageable actor, never match).
    ///
    /// Phase XXIII-B fix: this never excluded the shooter itself. A real client crash traced back
    /// to Skeleton — the one ECS-damageable species that also fires projectiles — hitting itself on
    /// the very first movement step (the arrow spawns almost exactly at the shooter's own position),
    /// killing it a tick after spawn. Player-fired arrows never showed this because Player isn't an
    /// ECS entity, so this query could never match the shooter in that case. <paramref
    /// name="ownerRuntimeId"/> excludes whichever ECS entity actually fired this projectile,
    /// regardless of species.
    /// </summary>
    private EntityId? FindHitDamageableActor(float x, float y, float z, long ownerRuntimeId)
    {
        // The spatial index only narrows which chunks to look in — every exact check below (owner
        // exclusion, Health/Position still present, X/Z radius, Y hitbox) is unchanged from before
        // this phase, run against live component state, never cached bucket data.
        foreach (var candidateId in _actorSpatial.EnumerateNearby(x, z, HitRadius))
        {
            if (!_stores.Health.Has(candidateId)) continue; // may have died earlier this same tick
            if (_stores.Identities.TryGet(candidateId, out var identity) && identity.ActorRuntimeId == (ulong)ownerRuntimeId)
                continue;
            if (!_stores.Positions.TryGet(candidateId, out var pos)) continue;
            if (MathF.Abs(pos.X - x) > HitRadius || MathF.Abs(pos.Z - z) > HitRadius) continue;
            if (y < pos.Y || y > pos.Y + 2f) continue;
            return candidateId;
        }
        return null;
    }

    /// <summary>
    /// Dispatches through <see cref="DamageDispatch"/> to whichever migrated system actually owns
    /// the hit entity. Deliberately not a generic "any damageable actor" damage call inside the ECS
    /// itself — loot/XP/removal specifics stay per-system, exactly the "share data, not behavior"
    /// principle applied to a cross-species query result.
    /// </summary>
    private bool TryDamageActor(EntityId id, DamageSource source, float amount, IReadOnlyList<Player.Player> online, ulong currentTick) =>
        _damage.TryApplyDamage(id, source, amount, online, currentTick);

    private Player.Player? FindHitPlayer(long ownerRuntimeId, float x, float y, float z)
    {
        // The existing player snowball slice only targets Zombies/Minecarts. Concrete ranged
        // actors use an id not owned by an online player, which lets their projectile affect
        // players without silently introducing player-vs-player combat in this phase. Was an O(N)
        // online scan; PlayerManager already indexes RuntimeId -> Player (Player Melee Execution
        // Model phase), so this is now a direct O(1) lookup instead of a second full scan.
        if (_players.GetByRuntimeId(ownerRuntimeId) is not null) return null;

        // Spatial index narrows candidates only; every exact check below is unchanged.
        foreach (var player in _playerSpatial.EnumerateNearby(x, z, HitRadius))
        {
            if (!player.IsInGame || player.IsDead || player.RuntimeId == ownerRuntimeId) continue;
            if (MathF.Abs(player.PositionX - x) > HitRadius || MathF.Abs(player.PositionZ - z) > HitRadius) continue;
            if (y < player.PositionY || y > player.PositionY + 2f) continue;
            return player;
        }
        return null;
    }

    /// <summary>
    /// Phase XXIX: excludes fluid from projectile collision — matches PocketMine-MP and Dragonfly
    /// (neither gives a liquid block a collision box, so arrows structurally pass through water
    /// rather than splashing on it; see docs/history/phases/phase-xxix-ground-actor-physics-findings.md).
    /// A deliberate behavior change from the old "any non-air block hits" rule, not an oversight.
    /// </summary>
    private bool HitsWorld(float x, float y, float z) =>
        Blocks.BlocksMovement(_world.GetBlock((int)MathF.Floor(x), (int)MathF.Floor(y), (int)MathF.Floor(z)));

    private void Remove(EntityId id, IReadOnlyList<Player.Player> online)
    {
        if (!_stores.Entities.IsAlive(id)) return;
        if (!_stores.Identities.TryGet(id, out var identity)) return;
        _replication.Retire(id, online);
        _stores.DestroyActor(identity.ActorRuntimeId, id);
        RemovalCount++;
    }
}
