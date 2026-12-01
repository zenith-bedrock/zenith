using Zenith.Gameplay.Ports;
using Zenith.Ecs;
using Zenith.Gameplay.Runtime;
using Zenith.Player;
using Zenith.World;

using Zenith.Gameplay.Survival;
namespace Zenith.Gameplay.Entities;

/// <summary>
/// Phase XVIII, Priority 4 — a boss-shaped pressure test on "does behavior complexity exceed what
/// one concrete System can reasonably own." It does not: phase transition, melee, and the area slam
/// are three straightforward concrete blocks in this one file, same shape as every other mob
/// system. No component system was needed beyond the one feature-specific <see cref="GolemState"/>.
/// See docs/history/phases/phase-xviii-runtime-pressure-findings.md.
///
/// Melee/loot/XP bookkeeping reuses <see cref="DamageableActorCombat"/> unmodified. The area slam
/// (<see cref="TrySlam"/>) is the first mob ability to damage more than one player in a single
/// action — it turned out to need nothing new: <see cref="PlayerDamage.ApplyCore"/> is already
/// per-player, so looping over everyone in range was sufficient. Player-side knockback was
/// deliberately NOT added: player position is client-authoritative everywhere else in this
/// codebase (see docs/entities.md's capability matrix), and inventing server-pushed player
/// movement for one ability would be exactly the kind of speculative mechanism this project avoids
/// building ahead of a second real need.
///
/// ECS-authoritative since this migration (see ADR §132, docs/adr/0132-migrate-creeper-enderman-golem-fish-onto-the-ecs-re.md): Position/
/// Health/ActorIdentity/DespawnTracking live in the shared <see cref="EntityRuntime"/> stores,
/// Velocity.Y is reused as gravity fall-speed (Phase XXIX convention), and only
/// <see cref="GolemState"/> (enrage/target/cooldowns) is feature-specific. The boss-phase branching
/// and multi-target slam needed no new ECS primitive — both already operated on world-space
/// coordinates and <see cref="PlayerDamage"/>, independent of what backs Golem's own storage.
/// </summary>
[GameSystem("golem")]
sealed class GolemSystem : MobSystem<GolemState>
{
    private const float SpawnDistance = 6f;
    private const float DetectionDistance = 20f;
    private float AttackDistance => _mob.Definition.Melee!.Reach;
    private const float MovePerTick = 0.07f;
    private const float EnrageHealthFraction = 0.5f;
    private const int SlamCooldownTicks = 100; // 5s @ 20 TPS.
    private const float SlamRadius = 4f;
    private const float SlamDamage = 8f;
    /// <summary>
    /// Phase XXIII-B — vanilla parity: a naturally-spawned Iron Golem is passive until a player
    /// attacks it directly or attacks a villager it can "see" (Zenith has no village/reputation
    /// system, so proximity + a short recency window stands in for that — see
    /// <c>Player.LastVillagerAttack</c>'s doc comment). Confirmed against the Minecraft Wiki: golems
    /// retaliate against their own attacker, and become hostile toward a player who damages a
    /// villager near them.
    /// </summary>
    private const int ProvokeWindowTicks = 200; // 10s @ 20 TPS.

    private readonly GroundMobBody _body;
    private ulong _currentTick;

    public GolemSystem(World.World world, PlayerManager players, EntityRuntime stores, ItemPalette itemPalette)
        : base(MobDefinitions.Golem, world, players, stores, itemPalette)
    {
        _body = new GroundMobBody(world, stores, players);
    }

    internal IReadOnlyList<EntityId> Golems => Entities;
    internal ComponentStore<GolemState> GolemStates => States;

    internal long SlamCount { get; private set; }

    protected override void BeginTick(GameClock clock) => _currentTick = clock.CurrentTick;

    protected override void Think(EntityId id, GameClock clock, IReadOnlyList<Player.Player> online)
    {
        if (!_stores.Health.TryGet(id, out var healthComponent)) return;
        ref var state = ref States.GetRef(id);
        state.IsEnraged = healthComponent.State.Current <= healthComponent.State.Maximum * EnrageHealthFraction;

        var target = FindProvokedTarget(id, online);
        if (target is not null)
        {
            AdvanceTowardTarget(id, target);
            TryAttackPlayer(id, target, clock, online);
        }
        if (state.IsEnraged)
            TrySlam(id, online, clock);

        _body.ApplyGravity(id);
    }

    /// <summary>The feature-specific composition step every migrated actor needs on top of <see cref="EntityRuntime.CreateActor"/>.</summary>
    internal EntityId SpawnGolem(float x, float y, float z) => SpawnWith(x, y, z);

    /// <summary>Concrete Golem health/removal operation — same shape as every other migrated actor's. A player attacker provokes retaliation (self-defense — vanilla golems always fight back).</summary>
    public override bool TryApplyDamage(EntityId id, DamageSource source, float amount, IReadOnlyList<Player.Player> online, ulong currentTick)
    {
        if (source.OwnerRuntimeId is { } attackerId && States.Has(id))
        {
            ref var state = ref States.GetRef(id);
            state.TargetPlayerRuntimeId = attackerId;
        }

        return base.TryApplyDamage(id, source, amount, online, currentTick);
    }

    /// <summary>
    /// Phase XXIII-B — replaces the old "always attack the nearest player" boss behavior: a golem
    /// stays passive until provoked (see <see cref="ProvokeWindowTicks"/>'s doc comment), then
    /// retains that specific player as its target the same way Zombie/Spider retain theirs.
    /// </summary>
    private Player.Player? FindProvokedTarget(EntityId id, IReadOnlyList<Player.Player> online)
    {
        ref var state = ref States.GetRef(id);
        if (!_stores.Positions.TryGet(id, out var pos)) return null;

        if (state.TargetPlayerRuntimeId is { } retainedId)
        {
            var retained = _players.GetByRuntimeId(retainedId);
            if (retained is not null && IsTargetValid(pos, retained))
                return retained;
            state.TargetPlayerRuntimeId = null;
        }

        foreach (var player in online)
        {
            if (!player.IsInGame || player.IsDead) continue;
            if (player.LastVillagerAttack is not { } attack) continue;
            if (_currentTick - attack.Tick > ProvokeWindowTicks) continue;

            var dx = attack.X - pos.X;
            var dz = attack.Z - pos.Z;
            if (dx * dx + dz * dz > DetectionDistance * DetectionDistance) continue;

            state.TargetPlayerRuntimeId = player.RuntimeId;
            return player;
        }

        return null;
    }

    private static bool IsTargetValid(Position pos, Player.Player target)
    {
        if (!target.IsInGame || target.IsDead) return false;
        var dx = target.PositionX - pos.X;
        var dz = target.PositionZ - pos.Z;
        return dx * dx + dz * dz <= DetectionDistance * DetectionDistance;
    }

    private void AdvanceTowardTarget(EntityId id, Player.Player target)
    {
        if (!_stores.Positions.TryGet(id, out var pos)) return;
        var dx = target.PositionX - pos.X;
        var dz = target.PositionZ - pos.Z;
        var distanceSquared = dx * dx + dz * dz;
        if (distanceSquared <= AttackDistance * AttackDistance || distanceSquared <= 0.0001f) return;

        var length = MathF.Sqrt(distanceSquared);
        var dxn = dx / length;
        var dzn = dz / length;
        var distance = MathF.Min(MovePerTick, length - AttackDistance);
        if (_body.TryMove(id, pos.X + dxn * distance, pos.Z + dzn * distance))
        {
            ref var p = ref _stores.Positions.GetRef(id);
            p.Yaw = LookMath.MoveYawTowards(p.Yaw, LookMath.YawTowards(dxn, dzn), LookMath.DefaultMaxTurnDegreesPerTick);
        }
    }

    private void TryAttackPlayer(EntityId id, Player.Player target, GameClock clock, IReadOnlyList<Player.Player> online) =>
        _mob.TryMeleeAttack(id, target, clock.CurrentTick, online);

    /// <summary>
    /// Area ability, only reachable once enraged: damages every player within <see cref="SlamRadius"/>
    /// in one action. The first mob ability to hit more than one player at once — turned out to need
    /// no new primitive, just a loop over <see cref="PlayerDamage.ApplyCore"/>, which was already
    /// per-player and had no assumption baked in that only one player could be hit per call.
    /// </summary>
    private void TrySlam(EntityId id, IReadOnlyList<Player.Player> online, GameClock clock)
    {
        ref var state = ref States.GetRef(id);
        if (clock.CurrentTick < state.NextSlamTick) return;
        if (!_stores.Positions.TryGet(id, out var pos)) return;
        if (!_stores.Identities.TryGet(id, out var identity)) return;

        var radiusSquared = SlamRadius * SlamRadius;
        var hitAny = false;
        foreach (var player in online)
        {
            if (!player.IsInGame || player.IsDead) continue;
            var dx = player.PositionX - pos.X;
            var dz = player.PositionZ - pos.Z;
            if (dx * dx + dz * dz > radiusSquared) continue;
            var result = PlayerDamage.ApplyCore(
                player, _players, DamageSource.MeleeFrom(identity.ActorUniqueId), SlamDamage, clock.CurrentTick, dx, dz, new HitOrigin(pos.X, pos.Z));
            result.Conclude(online);
            if (result.Outcome == PlayerDamageOutcome.Blocked) _mob.PushedBackByShield(id, player); // ADR §227
            if (result.Applied)
                hitAny = true;
        }

        if (!hitAny) return;
        ref var s = ref States.GetRef(id);
        s.NextSlamTick = clock.CurrentTick + SlamCooldownTicks;
        SlamCount++;
        foreach (var peer in online)
            if (peer.IsInGame)
                peer.Client.World.SendSoundCue(SoundCue.IronGolemAttack, pos.X, pos.Y, pos.Z);
    }
}
