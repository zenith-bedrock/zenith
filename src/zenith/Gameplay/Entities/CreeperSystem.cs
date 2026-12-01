using Zenith.Gameplay.WorldInteraction;
using Zenith.Gameplay.Policy;
using Zenith.Gameplay.Ports;
using Zenith.Ecs;
using Zenith.Gameplay.Runtime;
using Zenith.Player;
using Zenith.World;

using Zenith.Gameplay.Survival;
namespace Zenith.Gameplay.Entities;

/// <summary>
/// First "different death behavior" ground mob (Phase XV). Combat/loot/XP bookkeeping for a
/// player-caused kill is shared via <see cref="DamageableActorCombat"/>, same as every other
/// migrated mob. The fuse → explosion → area damage chain is entirely local to this system: it is
/// not a form of "taking damage," it is a self-triggered removal that happens to reuse
/// <see cref="DamageableActorCombat.TryApplyDamage"/> for its own death/loot/XP/removal bookkeeping
/// (a lethal self-inflicted hit is still exactly that bookkeeping) while area damage to nearby
/// players is applied separately through the ordinary <see cref="PlayerDamage"/> path.
///
/// ECS-authoritative since this migration (see ADR §132, docs/adr/0132-migrate-creeper-enderman-golem-fish-onto-the-ecs-re.md): Position/
/// Health/ActorIdentity/DespawnTracking live in the shared <see cref="EntityRuntime"/> stores,
/// Velocity.Y is reused as gravity fall-speed (Phase XXIX convention), and only
/// <see cref="CreeperState"/> (target, fuse state) is feature-specific. The fuse/explosion/
/// area-damage logic itself did not need any new ECS primitive: the explosion loop already reads
/// world-space coordinates and calls <see cref="PlayerDamage.ApplyCore"/> per player, independent
/// of what backs the Creeper's own storage.
/// </summary>
[GameSystem("creeper")]
sealed class CreeperSystem : MobSystem<CreeperState>
{
    private static readonly IReadOnlySet<string> CreeperEvents = new HashSet<string>(StringComparer.Ordinal) { MobEvents.BecomeCharged };

    private readonly GroundMobBody _body;
    /// <summary>The pack's nearest_attackable_target (ADR §228).</summary>
    private readonly MobTargetSelector _targets;
    /// <summary>The pack's movement and melee_attack chase (ADR §229).</summary>
    private readonly MobChase _chase;
    /// <summary>The pack's behavior.swell and minecraft:explode (ADR §230).</summary>
    private readonly SwellProfile _swell;
    /// <summary>The blast routine; its <see cref="Explosion.Mobs"/> is wired at composition so a creeper hurts other species too.</summary>
    internal Explosion Explosion { get; }

    public CreeperSystem(
        World.World world, PlayerManager players, EntityRuntime stores, ItemPalette itemPalette, EnvironmentChangePolicies environment,
        Random? random = null, PathFinder? paths = null)
        : base(MobDefinitions.Creeper, world, players, stores, itemPalette, random: random, handledEvents: CreeperEvents)
    {
        _body = _mob.CreateBody();
        _targets = _mob.CreateTargetSelector(_body);
        _chase = _mob.CreateChase(_body, paths);
        _swell = Definition.Swell ?? throw new InvalidDataException($"{MobDefinitions.ResourceName}: '{Definition.Name}' has no swell.");
        Explosion = new Explosion(world, players, stores, environment, random ?? new Random());
    }

    internal IReadOnlyList<EntityId> Creepers => Entities;
    internal ComponentStore<CreeperState> CreeperStates => States;

    internal long ExplosionCount { get; private set; }

    protected override void OnDamageEvent(EntityId id, string eventName, IReadOnlyList<Player.Player> online)
    {
        if (eventName != MobEvents.BecomeCharged || !States.Has(id)) return;
        ref var state = ref States.GetRef(id);
        if (state.IsCharged) return;
        state.IsCharged = true;
        var fusing = state.IsFusing;

        if (!_stores.Identities.TryGet(id, out var identity)) return;
        foreach (var peer in online)
            if (_replication.Viewers.Contains((identity.ActorUniqueId, peer.RuntimeId)))
                peer.Client.Entity.SendActorPowered(identity.ActorRuntimeId, powered: true, ignited: fusing);
    }

    /// <summary>
    /// One tick of the creeper, Falcon's <c>SwellGoal</c> and <c>CreeperActor::tick</c> run on the pack's numbers (ADR §230):
    /// <list type="bullet">
    /// <item>the swell goal runs while the fuse has any count or the target is nearer than <c>start_distance</c>; it holds the creeper still
    /// and looks at the target, and the fuse counts up while the target is within <c>stop_distance</c> and in sight, down otherwise;</item>
    /// <item>otherwise the melee_attack goal chases the target (ADR §229) and the fuse counts down;</item>
    /// <item>the fuse shows lit while its count is above zero, and the creeper explodes when it reaches the explode component's fuse length.</item>
    /// </list>
    /// </summary>
    protected override void Think(EntityId id, GameClock clock, IReadOnlyList<Player.Player> online)
    {
        if (!_stores.Positions.TryGet(id, out var pos)) return;
        var target = _targets.Select(pos, ref States.GetRef(id).Target, online);
        ref var state = ref States.GetRef(id);
        var distanceSquared = target is null ? float.MaxValue : GroundMobBody.DistanceSquared(pos, target); // 3D (ADR §216)
        int direction;
        if (state.Swell > 0 || distanceSquared < _swell.StartDistance * _swell.StartDistance)
        {
            var keeps = target is not null && distanceSquared <= _swell.StopDistance * _swell.StopDistance && _body.CanSee(pos, _mob.EyeHeight, target);
            direction = keeps ? 1 : -1;
            _chase.Stop(id); // the swell goal stops the navigation
            if (target is not null) _body.Face(id, target);
        }
        else
        {
            direction = -1;
            if (target is not null) _chase.Melee(id, target, clock);
        }

        state = ref States.GetRef(id);
        state.Swell = Math.Max(0, state.Swell + direction);
        SetIgnited(id, state.Swell > 0, online);
        if (States.GetRef(id).Swell >= _swell.FuseTicks)
        {
            Explode(id, online, clock.CurrentTick);
            return;
        }

        _chase.ApplyGravity(id, clock);
    }

    /// <summary>The feature-specific composition step every migrated actor needs on top of <see cref="EntityRuntime.CreateActor"/>.</summary>
    internal EntityId SpawnCreeper(float x, float y, float z) => SpawnWith(x, y, z);

    /// <summary>A viewer that arrives while the fuse is lit or the creeper is charged must see those flags.</summary>
    protected override void ReconcileViewers(EntityId id, IReadOnlyList<Player.Player> online) =>
        _replication.Reconcile(id, online, (peer, identity) =>
        {
            if (!States.TryGet(id, out var state)) return;
            if (state.IsCharged)
                peer.Client.Entity.SendActorPowered(identity.ActorRuntimeId, powered: true, ignited: state.IsFusing);
            else if (state.IsFusing)
                peer.Client.Entity.SendActorIgnited(identity.ActorRuntimeId, true);
        });

    /// <summary>
    /// Phase XXIII fix — Creeper never broadcast its Ignited state at all, so a real client never
    /// showed the fuse-lit swell/flash animation. FLAGS bit 10 confirmed against bedrock-protocol's
    /// <c>EntityMetadataFlags::IGNITED</c> and gophertunnel's <c>EntityDataFlagIgnited</c> (both match
    /// Zenith's existing Sneaking/Sprinting/ShowName bit numbers exactly, high confidence). Sent only
    /// on the false→true/true→false transition, not every tick.
    /// </summary>
    private void SetIgnited(EntityId id, bool ignited, IReadOnlyList<Player.Player> online)
    {
        ref var state = ref States.GetRef(id);
        if (state.IsFusing == ignited) return;
        state.IsFusing = ignited;
        var charged = state.IsCharged;

        if (!_stores.Identities.TryGet(id, out var identity)) return;
        foreach (var peer in online)
        {
            if (!_replication.Viewers.Contains((identity.ActorUniqueId, peer.RuntimeId))) continue;
            if (charged) peer.Client.Entity.SendActorPowered(identity.ActorRuntimeId, powered: true, ignited: ignited);
            else peer.Client.Entity.SendActorIgnited(identity.ActorRuntimeId, ignited);
        }
    }

    /// <summary>
    /// The blast, then the creeper is removed without a death (ADR §219): no loot, no experience, no death animation, as BDS despawns
    /// it. Area damage to nearby players is a distinct, Creeper-only concept: the combat helper never touches player health.
    /// </summary>
    private void Explode(EntityId id, IReadOnlyList<Player.Player> online, ulong currentTick)
    {
        if (!_stores.Positions.TryGet(id, out var pos)) return;
        var explosionX = pos.X;
        var explosionY = pos.Y;
        var explosionZ = pos.Z;
        var power = States.TryGet(id, out var state) && state.IsCharged ? _swell.ChargedPower : _swell.Power;

        ExplosionCount++;

        Explosion.Detonate(explosionX, explosionY, explosionZ, power, online, currentTick, excluding: id);
        // The creeper is spent, not killed: BDS (and Falcon's MobExplode) despawn it, so it drops no loot, gives no experience and
        // plays no death (ADR §219).
        _replication.RemoveNow(id, online);

        var blockUpdates = Explosion.Destroyed;
        foreach (var peer in online)
        {
            if (!peer.IsInGame) continue;
            peer.Client.World.SendExplosionParticles(explosionX, explosionY, explosionZ);
            peer.Client.World.SendSoundCue(SoundCue.Explosion, explosionX, explosionY, explosionZ);
            if (blockUpdates.Count > 0)
                peer.Client.World.PublishUpdateBlocks(blockUpdates);
        }
    }



}
