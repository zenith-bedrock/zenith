using Zenith.Gameplay.Ports;
using Zenith.Ecs;
using Zenith.Gameplay.Runtime;
using Zenith.Player;
using Zenith.World;

using Zenith.Gameplay.Survival;
namespace Zenith.Gameplay.Entities;

/// <summary>
/// The iron golem: passive until provoked (its own attacker, or a player who hurt a villager near it), then it chases and hits with the
/// pack's <c>melee_box_attack</c>, throwing the player with its <c>apply_knockback_rules</c> preset (ADR §230). The enrage and area slam
/// it once had are not in the pack and are gone. Position, health, identity and despawn tracking live in the shared
/// <see cref="EntityRuntime"/> stores (ADR §132); only <see cref="GolemState"/> (the provoked target) is its own.
/// </summary>
[GameSystem("golem")]
sealed class GolemSystem : MobSystem<GolemState>
{
    /// <summary>
    /// How near a villager attack must happen for a golem to take it as its own (ADR §229). BDS's golem defends the village whose
    /// aggressors it hears about (<c>defend_village_target</c>); Zenith has no villages, so this stands in for the village, and the
    /// pack has no number for it.
    /// </summary>
    private const float ProvokeRadius = 20f;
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
    /// <summary>The pack's movement and melee_box_attack chase (ADR §229).</summary>
    private readonly MobChase _chase;
    private ulong _currentTick;

    public GolemSystem(World.World world, PlayerManager players, EntityRuntime stores, ItemPalette itemPalette, PathFinder? paths = null)
        : base(MobDefinitions.Golem, world, players, stores, itemPalette)
    {
        _body = _mob.CreateBody();
        _chase = _mob.CreateChase(_body, paths);
    }

    internal IReadOnlyList<EntityId> Golems => Entities;
    internal ComponentStore<GolemState> GolemStates => States;

    protected override void BeginTick(GameClock clock) => _currentTick = clock.CurrentTick;

    protected override void Think(EntityId id, GameClock clock, IReadOnlyList<Player.Player> online)
    {
        var target = FindProvokedTarget(id, online);
        // Its melee_box_attack: walk, look and hit, throwing the player with its apply_knockback_rules (ADR §229, §230).
        if (target is not null && _chase.Melee(id, target, clock))
            _mob.TryMeleeAttack(id, target, clock.CurrentTick, online);

        _chase.ApplyGravity(id, clock);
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
            // Falcon's DefendVillageTargetGoal keeps its target within the follow range (ADR §229).
            if (retained is not null && GroundMobBody.IsTargetValid(pos, retained, _chase.Movement.FollowRange, out _))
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
            if (dx * dx + dz * dz > ProvokeRadius * ProvokeRadius) continue;

            state.TargetPlayerRuntimeId = player.RuntimeId;
            return player;
        }

        return null;
    }

}
