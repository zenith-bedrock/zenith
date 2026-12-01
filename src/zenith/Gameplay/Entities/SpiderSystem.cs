using Zenith.Gameplay.Ports;
using Zenith.Ecs;
using Zenith.Gameplay.Runtime;
using Zenith.Player;
using Zenith.World;

using Zenith.Gameplay.Survival;
namespace Zenith.Gameplay.Entities;

/// <summary>
/// Phase XXII — sixth ECS-authoritative actor. Position/Health/ActorIdentity/DespawnTracking live
/// in <see cref="EntityRuntime"/>'s shared component stores; only <see cref="SpiderState"/>
/// (retained target, attack cooldown) is feature-specific and owned here — same shape as
/// <see cref="ZombieState"/>, kept separate for the same reason described there. Spider never had
/// knockback (that stayed Zombie-only since Phase XVI), so nothing here reads or writes
/// <c>Velocity.X</c>/<c>Velocity.Z</c> — but Phase XXIX attaches the component anyway and reuses
/// <c>Velocity.Y</c> as every ground mob's gravity fall-speed.
///
/// A spider's bite is plain melee: in the pack only the cave spider poisons (0, 7 or 15 seconds by difficulty), and the plain spider's
/// data has no effect at all, so this system applies none.
/// </summary>
[GameSystem("spider")]
sealed class SpiderSystem : MobSystem<SpiderState>
{

    private readonly GroundMobBody _body;
    /// <summary>The pack's nearest_attackable_target (ADR §228).</summary>
    private readonly MobTargetSelector _targets;
    /// <summary>The pack's movement and melee chase (ADR §229).</summary>
    private readonly MobChase _chase;

    public SpiderSystem(
        World.World world, PlayerManager players, EntityRuntime stores, ItemPalette itemPalette, Random? random = null, PathFinder? paths = null)
        : base(MobDefinitions.Spider, world, players, stores, itemPalette, random: random)
    {
        _body = _mob.CreateBody();
        _targets = _mob.CreateTargetSelector(_body);
        _chase = _mob.CreateChase(_body, paths);
    }

    internal IReadOnlyList<EntityId> Spiders => Entities;
    internal ComponentStore<SpiderState> SpiderStates => States;

    protected override void Think(EntityId id, GameClock clock, IReadOnlyList<Player.Player> online)
    {
        if (!_stores.Positions.TryGet(id, out var pos)) return;
        var target = _targets.Select(pos, ref States.GetRef(id).Target, online);
        // The attack goal runs while its target is within the follow range: it walks, looks and tries to hit (ADR §229, §230).
        if (target is not null && _chase.Melee(id, target, clock))
            _mob.TryMeleeAttack(id, target, clock.CurrentTick, online);
        _chase.ApplyGravity(id, clock);
    }

    /// <summary>The feature-specific composition step every migrated actor needs on top of <see cref="EntityRuntime.CreateActor"/>.</summary>
    internal EntityId SpawnSpider(float x, float y, float z) => SpawnWith(x, y, z);
}
