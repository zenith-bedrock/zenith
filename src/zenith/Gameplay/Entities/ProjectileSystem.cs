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
/// item 21) was replaced with a real cross-species hit query: <see cref="Sweep"/>
/// resolves candidates against the shared <see cref="ActorSpatialIndex"/> (<c>stores.Actors</c>, ADR §193), built once per tick for every
/// area query. Which system owns the hit entity and applies the damage is resolved via <see cref="DamageDispatch"/>, a small
/// registered-handler list, not a hardcoded per-species chain. The history of this index (a local one first, Phase XXVIII) is in
/// docs/history/phases/phase-xxviii-spatial-query-scaling-findings.md.
/// </summary>
[GameSystem("projectile")]
sealed class ProjectileSystem : IGameSystem
{

    private const float HitRadius = 0.55f;
    internal const int DefaultLifetimeTicks = 80;

    /// <summary>What a projectile deals this hit (ADR §400): from its speed at the hit, as the pack's <c>impact_damage</c> says.</summary>
    private int ImpactDamageOf(in ProjectileConfig config, in Velocity velocity) =>
        config.ImpactDamage is { } impact
            ? impact.Damage(MathF.Sqrt(velocity.X * velocity.X + velocity.Y * velocity.Y + velocity.Z * velocity.Z), config.Critical, _random)
            : 0;

    private readonly World.World _world;
    private readonly PlayerManager _players;
    private readonly EntityRuntime _stores;
    private readonly ComponentStore<ProjectileState> _projectiles;
    private readonly DamageDispatch _damage;
    private readonly Random _random;
    private readonly PlayerSpatialIndex _playerSpatial;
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
    public bool LaunchFromPlayer(in ProjectileConfig config, Player.Player player, IReadOnlyList<Player.Player> online) =>
        LaunchFromPlayer(config, player, online, powerScale: 1f, spread: false, yawOffset: 0f);

    /// <summary>
    /// Launches along the look at the pack's power scaled by <paramref name="powerScale"/> (a bow's draw, ADR §401), <paramref
    /// name="yawOffset"/> degrees to the side (a multishot arrow), and when <paramref name="spread"/> is set with the pack's gaussian
    /// spread of <c>0.0075 × max(uncertainty_base − difficulty × uncertainty_multiplier, 0)</c> on each axis, as Falcon's
    /// <c>spawnProjectile</c> and a mob's shot (ADR §221).
    /// </summary>
    public bool LaunchFromPlayer(in ProjectileConfig config, Player.Player player, IReadOnlyList<Player.Player> online, float powerScale, bool spread,
        float yawOffset)
    {
        // Along the look, with the pack's angle_offset added to the pitch, at the pack's power (ADR §221; Falcon's throw).
        var (dx, dy, dz) = SkeletonAim.Direction(player.Pitch + config.AngleOffset, player.Yaw + yawOffset);
        if (spread)
        {
            var amount = SkeletonAim.SpreadPerUncertainty *
                         MathF.Max(config.UncertaintyBase - (int)_world.Level.Difficulty.Value * config.UncertaintyMultiplier, 0f);
            dx += Gaussian() * amount;
            dy += Gaussian() * amount;
            dz += Gaussian() * amount;
        }
        var power = config.Power * powerScale;
        return TrySpawn(config, player.RuntimeId, player.PositionX, player.PositionY + 1.52f, player.PositionZ, dx * power, dy * power, dz * power,
            online);
    }

    private float Gaussian()
    {
        // Box–Muller: one standard normal draw.
        var u1 = 1f - _random.NextSingle();
        var u2 = _random.NextSingle();
        return MathF.Sqrt(-2f * MathF.Log(u1)) * MathF.Cos(2f * MathF.PI * u2);
    }

    public void Tick(GameClock clock, IReadOnlyList<Player.Player> online)
    {
        _replication.BeginTick(online);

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

    private void Advance(EntityId id, IReadOnlyList<Player.Player> online, ulong currentTick)
    {
        if (!_stores.Positions.TryGet(id, out var pos)) return;
        if (!_stores.Velocities.TryGet(id, out var vel)) return;
        if (!_projectiles.TryGet(id, out var state)) return;

        if (state.Stuck)
        {
            TickStuck(id, pos, state, online);
            return;
        }

        var config = state.Config;
        var maxLifetime = config.MaxLifetimeTicks > 0 ? config.MaxLifetimeTicks : DefaultLifetimeTicks;
        var nextX = pos.X + vel.X;
        var nextY = pos.Y + vel.Y;
        var nextZ = pos.Z + vel.Z;
        var onFire = UpdateFire(id, ref state, nextX, nextY, nextZ, online);

        // The whole step is swept, so a fast arrow (3 blocks a tick from a bow) cannot pass through a body or a wall between two ticks
        // (ADR §401); the first thing along the step is what it hits.
        var sweep = Sweep(pos.X, pos.Y, pos.Z, vel.X, vel.Y, vel.Z, state.OwnerRuntimeId, currentTick);
        var (hitX, hitY, hitZ) = (pos.X + vel.X * sweep.Fraction, pos.Y + vel.Y * sweep.Fraction, pos.Z + vel.Z * sweep.Fraction);

        if (sweep.Actor is { } actorId)
        {
            if (config.ImpactDamage is not null)
                TryDamageActor(actorId, DamageSource.Projectile(state.OwnerRuntimeId), ImpactDamageOf(config, vel), online, currentTick);
            if (onFire && _bodies is not null) HazardSystem.Ignite(_bodies.Mob(actorId), ProjectileConfig.HitIgniteTicks, online);
            ConcludeImpact(config, new ProjectileHit(state.OwnerRuntimeId, hitX, hitY, hitZ, vel.X, vel.Y, vel.Z, actorId, null, null, currentTick, online, onFire, config.Potion));
            Remove(id, online);
            return;
        }

        if (sweep.Player is { } player)
        {
            if (config.ImpactDamage is not null)
            {
                // Knockback direction follows the arrow's own flight, not the shooter's position —
                // matches vanilla (an arrow that curved under gravity still knocks the target the way
                // it was actually travelling at impact).
                // Where it comes from, for a shield: one step back along its flight, where it is now (Falcon: hit position − motion).
                var result = PlayerDamage.ApplyCore(
                    player, _players, DamageSource.Projectile(state.OwnerRuntimeId), ImpactDamageOf(config, vel), currentTick,
                    vel.X, vel.Z, new HitOrigin(pos.X, pos.Z));
                result.Conclude(online);
                // A blocked projectile stops there: no fire and no potion reach the player, as in BDS, where only a dealt hit applies them
                // (ADR §227).
                if (result.Outcome == PlayerDamageOutcome.Blocked)
                {
                    Remove(id, online);
                    return;
                }
            }
            if (onFire && !player.IsDead) HazardSystem.Ignite(Living.OfPlayer(player, _players), ProjectileConfig.HitIgniteTicks, online);
            ConcludeImpact(config, new ProjectileHit(state.OwnerRuntimeId, hitX, hitY, hitZ, vel.X, vel.Y, vel.Z, null, player, null, currentTick, online, onFire, config.Potion));
            Remove(id, online);
            return;
        }

        if (sweep.Block is { } hitBlock)
        {
            var hit = new ProjectileHit(state.OwnerRuntimeId, hitX, hitY, hitZ, vel.X, vel.Y, vel.Z, null, null, hitBlock, currentTick, online, onFire, config.Potion);
            var block = _world.GetBlock(hitBlock.X, hitBlock.Y, hitBlock.Z);
            foreach (var handler in _blockHits) handler.OnBlockHit(hit, block);
            ConcludeImpact(config, hit);
            if (config.StickShakeTicks is { } shake) Plant(id, hitX, hitY, hitZ, hitBlock, shake, online);
            else Remove(id, online);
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

    /// <summary>What a projectile's step hits first: a damageable actor, a player or a block, at a fraction of the step.</summary>
    private readonly record struct SweepHit(float Fraction, EntityId? Actor, Player.Player? Player, (int X, int Y, int Z)? Block);

    /// <summary>
    /// Sweeps one step from (<paramref name="x"/>, <paramref name="y"/>, <paramref name="z"/>) along the velocity and returns the first
    /// thing it touches (ADR §401). Bodies are the same boxes as before (<see cref="HitRadius"/> around the feet, two blocks tall); a tie
    /// goes to an actor, then a player, then the block.
    ///
    /// Any ECS entity with both Health and Position is a candidate, whichever system spawned it (the cross-species hit test of phase
    /// XXI). The shooter is excluded by its runtime id, whatever its species (phase XXIII-B: a skeleton once shot itself on its arrow's
    /// first step), and a player's projectile hits other players but never its shooter. The spatial indexes only narrow the candidates;
    /// every exact check runs against live component state.
    /// </summary>
    private SweepHit Sweep(float x, float y, float z, float dx, float dy, float dz, long ownerRuntimeId, ulong tick)
    {
        var best = new SweepHit(float.PositiveInfinity, null, null, null);
        var (midX, midZ) = (x + dx * 0.5f, z + dz * 0.5f);
        var reach = MathF.Sqrt(dx * dx + dz * dz) * 0.5f + HitRadius;

        foreach (var candidateId in _stores.Actors.Near(midX, midZ, reach, tick))
        {
            if (!_stores.Health.Has(candidateId)) continue; // may have died earlier this same tick
            if (_stores.Identities.TryGet(candidateId, out var identity) && identity.ActorRuntimeId == (ulong)ownerRuntimeId)
                continue;
            if (!_stores.Positions.TryGet(candidateId, out var pos)) continue;
            if (BodyBox(pos.X, pos.Y, pos.Z).TryClipSegment(x, y, z, dx, dy, dz, out var fraction) && fraction < best.Fraction)
                best = new SweepHit(fraction, candidateId, null, null);
        }

        foreach (var player in _playerSpatial.EnumerateNearby(midX, midZ, reach))
        {
            if (!player.IsInGame || player.IsDead || player.RuntimeId == ownerRuntimeId) continue;
            if (BodyBox(player.PositionX, player.PositionY, player.PositionZ).TryClipSegment(x, y, z, dx, dy, dz, out var fraction) &&
                fraction < best.Fraction)
                best = new SweepHit(fraction, null, player, null);
        }

        if (FirstSolidCell(x, y, z, dx, dy, dz) is { } cell && cell.Fraction < best.Fraction)
            best = new SweepHit(cell.Fraction, null, null, cell.Block);
        return float.IsPositiveInfinity(best.Fraction) ? new SweepHit(1f, null, null, null) : best;
    }

    private static Geometry.Aabb BodyBox(float x, float feetY, float z) =>
        new(x - HitRadius, feetY, z - HitRadius, x + HitRadius, feetY + 2f, z + HitRadius);

    /// <summary>
    /// The first cell along the step whose block stops a projectile, walking the cells the step crosses in order (a voxel traversal).
    /// Fluids do not stop it (phase XXIX: neither PocketMine-MP nor Dragonfly gives a liquid a collision box, so arrows pass through
    /// water). The cell the step starts in counts only if it is solid.
    /// </summary>
    private ((int X, int Y, int Z) Block, float Fraction)? FirstSolidCell(float x, float y, float z, float dx, float dy, float dz)
    {
        var (cx, cy, cz) = ((int)MathF.Floor(x), (int)MathF.Floor(y), (int)MathF.Floor(z));
        var (stepX, stepY, stepZ) = (Math.Sign(dx), Math.Sign(dy), Math.Sign(dz));
        var nextX = Boundary(x, dx, cx);
        var nextY = Boundary(y, dy, cy);
        var nextZ = Boundary(z, dz, cz);
        var (deltaX, deltaY, deltaZ) = (Delta(dx), Delta(dy), Delta(dz));
        var entered = 0f;
        // At most every cell the step can cross: a step of n blocks crosses at most n + 1 cells on each axis.
        var limit = 3 + (int)(MathF.Abs(dx) + MathF.Abs(dy) + MathF.Abs(dz)) + 3;
        for (var i = 0; i < limit && entered <= 1f; i++)
        {
            if (Blocks.BlocksMovement(_world.GetBlock(cx, cy, cz))) return ((cx, cy, cz), entered);
            if (nextX <= nextY && nextX <= nextZ) { entered = nextX; nextX += deltaX; cx += stepX; }
            else if (nextY <= nextZ) { entered = nextY; nextY += deltaY; cy += stepY; }
            else { entered = nextZ; nextZ += deltaZ; cz += stepZ; }
        }
        return null;

        static float Delta(float d) => MathF.Abs(d) < 1e-7f ? float.PositiveInfinity : 1f / MathF.Abs(d);

        // The fraction of the step at which it leaves the start cell along one axis.
        static float Boundary(float start, float d, int cell) =>
            MathF.Abs(d) < 1e-7f ? float.PositiveInfinity : d > 0 ? (cell + 1 - start) / d : (start - cell) / -d;
    }

    /// <summary>
    /// Dispatches through <see cref="DamageDispatch"/> to whichever migrated system actually owns
    /// the hit entity. Deliberately not a generic "any damageable actor" damage call inside the ECS
    /// itself — loot/XP/removal specifics stay per-system, exactly the "share data, not behavior"
    /// principle applied to a cross-species query result.
    /// </summary>
    private bool TryDamageActor(EntityId id, DamageSource source, float amount, IReadOnlyList<Player.Player> online, ulong currentTick) =>
        _damage.TryApplyDamage(id, source, amount, online, currentTick);

    /// <summary>A stuck arrow is removed after this many ticks (Falcon's <c>STUCK_ARROW_LIFETIME</c>, a minute).</summary>
    internal const int StuckLifetimeTicks = 1200;

    /// <summary>A player picks a stuck arrow up when it is within their box grown by this much sideways (Falcon's pickup reach).</summary>
    private const float PickupReachHorizontal = 1f;
    private const float PickupReachVertical = 0.5f;
    private const float PlayerWidth = 0.6f;
    private const float PlayerHeight = 1.8f;

    /// <summary>
    /// The projectile sticks where it struck the block (ADR §402, the pack's <c>stick_in_ground</c>, Falcon's <c>plantProjectile</c>): it stops,
    /// loses its critical bonus, and viewers see it quiver for the pack's shake time.
    /// </summary>
    private void Plant(EntityId id, float x, float y, float z, (int X, int Y, int Z) block, int shakeTicks, IReadOnlyList<Player.Player> online)
    {
        ref var state = ref _projectiles.GetRef(id);
        state.Stuck = true;
        (state.StuckX, state.StuckY, state.StuckZ) = block;
        state.StuckTicks = 0;
        state.Config = state.Config with { Critical = false };
        ref var p = ref _stores.Positions.GetRef(id);
        (p.X, p.Y, p.Z) = (x, y, z);
        _stores.Velocities.Set(id, default);
        if (!_stores.Identities.TryGet(id, out var identity)) return;
        foreach (var peer in online)
            if (peer.IsInGame) peer.Client.Entity.SendArrowShake(identity.ActorRuntimeId, shakeTicks);
    }

    /// <summary>
    /// A stuck projectile's tick (ADR §402, Falcon's <c>tickPlantedProjectile</c>): it falls again when its block no longer stops it, it is
    /// removed after <see cref="StuckLifetimeTicks"/>, and the first player close enough picks it up. A Creative player takes any stuck arrow
    /// and gets nothing; anyone else gets the arrow that was shot, if it gives one and their inventory takes it.
    /// </summary>
    private void TickStuck(EntityId id, Position pos, in ProjectileState state, IReadOnlyList<Player.Player> online)
    {
        ref var tracked = ref _projectiles.GetRef(id);
        if (!Blocks.BlocksMovement(_world.GetBlock(state.StuckX, state.StuckY, state.StuckZ)))
        {
            tracked.Stuck = false;
            return;
        }

        if (++tracked.StuckTicks >= StuckLifetimeTicks)
        {
            Remove(id, online);
            return;
        }

        var config = state.Config;
        foreach (var player in online)
        {
            if (!player.IsInGame || player.IsDead) continue;
            var reach = PlayerWidth * 0.5f + PickupReachHorizontal;
            if (MathF.Abs(pos.X - player.PositionX) > reach || MathF.Abs(pos.Z - player.PositionZ) > reach ||
                pos.Y < player.PositionY - PickupReachVertical || pos.Y > player.PositionY + PlayerHeight + PickupReachVertical)
                continue;

            var creative = player.GameMode == GameMode.Creative;
            if (!creative)
            {
                // Nothing to give outside Creative: the arrow stays until it expires.
                if (config.PickupCreativeOnly || config.Pickup.IsEmpty || config.Pickup.Count <= 0) continue;
                if (!player.Inventory.TryAdd(config.Pickup.Id, config.Pickup.Count)) continue;
                player.Client.Inventory.SendInventoryContent(player.Inventory);
                _world.Persistence.PersistInventory(player);
            }

            if (_stores.Identities.TryGet(id, out var identity))
                foreach (var peer in online)
                    if (peer.IsInGame) peer.Client.Entity.SendTakeItemActor(identity.ActorRuntimeId, (ulong)player.RuntimeId);
            Remove(id, online);
            return;
        }
    }

    private void Remove(EntityId id, IReadOnlyList<Player.Player> online)
    {
        if (!_stores.Entities.IsAlive(id)) return;
        if (!_stores.Identities.TryGet(id, out var identity)) return;
        _replication.Retire(id, online);
        _stores.DestroyActor(identity.ActorRuntimeId, id);
        RemovalCount++;
    }
}
