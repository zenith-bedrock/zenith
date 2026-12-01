using Zenith.Gameplay.Ports;
using Zenith.Ecs;
using Zenith.Gameplay.Runtime;
using Zenith.Player;
using Zenith.World;

using Zenith.Gameplay.Survival;
namespace Zenith.Gameplay.Entities;

/// <summary>
/// Phase XXI — first ECS-authoritative actor. Position/Health/Velocity/ActorIdentity/
/// DespawnTracking live in <see cref="EntityRuntime"/>'s shared component stores; only
/// <see cref="ZombieState"/> (retained target, attack cooldown) is feature-specific and owned
/// here. The old <c>Zombie</c> object and <c>ZombieStore</c> are gone — there is exactly one
/// authoritative copy of this data now, not a concrete object mirroring what the components
/// already hold. Combat/loot/XP bookkeeping moved to <see cref="DamageableActorCombat"/> (shared by every species). See docs/history/phases/phase-xxi-ecs-foundation-findings.md.
/// </summary>
[GameSystem("zombie")]
class ZombieSystem : MobSystem<ZombieState>
{

    private readonly GroundMobBody _body;
    /// <summary>The pack's nearest_attackable_target (ADR §228).</summary>
    private readonly MobTargetSelector _targets;
    /// <summary>The pack's movement and melee chase (ADR §229).</summary>
    private readonly MobChase _chase;

    public ZombieSystem(
        World.World world, PlayerManager players, EntityRuntime stores, ItemPalette itemPalette, Random? random = null, PathFinder? paths = null)
        : this(MobDefinitions.Zombie, world, players, stores, itemPalette, random, paths)
    {
    }

    /// <summary>A species that is a zombie in all but its data (the husk, ADR §234): its row gives its attack, speed and forms.</summary>
    protected ZombieSystem(
        MobDefinition definition, World.World world, PlayerManager players, EntityRuntime stores, ItemPalette itemPalette, Random? random,
        PathFinder? paths)
        : base(definition, world, players, stores, itemPalette, random: random)
    {
        _body = _mob.CreateBody();
        _targets = _mob.CreateTargetSelector(_body);
        _chase = _mob.CreateChase(_body, paths);
    }

    internal IReadOnlyList<EntityId> Zombies => Entities;
    internal ComponentStore<ZombieState> ZombieStates => States;

    protected override void Think(EntityId id, GameClock clock, IReadOnlyList<Player.Player> online)
    {
        if (!_stores.Positions.TryGet(id, out var pos)) return;
        var target = _targets.Select(pos, ref States.GetRef(id).Target, online);
        // The attack goal runs while its target is within the follow range: it walks, looks and tries to hit (ADR §229, §230).
        if (target is not null && _chase.Melee(id, target, clock))
            _mob.TryMeleeAttack(id, target, clock.CurrentTick, online);
        _chase.ApplyGravity(id, clock);
    }

    internal EntityId SpawnZombie(float x, float y, float z) => SpawnWith(x, y, z);
}
