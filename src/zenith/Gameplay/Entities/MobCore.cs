using Zenith.Gameplay.Ports;
using Zenith.Ecs;
using Zenith.Gameplay.Filters;
using Zenith.Gameplay.Loot;
using Zenith.Gameplay.Survival;
using Zenith.Player;
using Zenith.World;

namespace Zenith.Gameplay.Entities;

/// <summary>
/// The part of an ECS actor species that is the same for all of them: composing a new actor (identity, health,
/// velocity, despawn tracking), the replication state, and the damage / loot / experience / destruction sequence.
/// A species' system owns one of these plus whatever is truly its own (its state component, AI, attacks).
/// </summary>
sealed class MobCore
{
    private readonly EntityRuntime _stores;
    private readonly World.World _world;
    private readonly PlayerManager _players;
    private readonly LootTable _loot;
    private readonly Random _random;
    private readonly bool _withVelocity;
    /// <summary>The definition as a baby sees it (its box), and the loot a baby drops (ADR §233); null for a species with no baby.</summary>
    private readonly MobDefinition? _babyDefinition;
    private readonly LootTable? _babyLoot;

    public MobCore(
        MobDefinition definition, World.World world, PlayerManager players, EntityRuntime stores, ItemPalette itemPalette,
        bool trackPoses = true, bool withVelocity = true, Random? random = null)
    {
        Definition = definition;
        ItemPalette = itemPalette;
        _world = world;
        _players = players;
        _stores = stores;
        _loot = LootTables.Get(definition.LootTable);
        _random = random ?? Random.Shared;
        _withVelocity = withVelocity;
        if (definition.Baby is { } baby)
        {
            _babyDefinition = definition with { CollisionBox = baby.CollisionBox };
            _babyLoot = baby.Drops ? _loot : new LootTable(definition.LootTable + "_baby", []);
        }
        Replication = ActorReplication.ForMob(stores, definition.Kind, trackPoses, FormOf);
    }

    public MobDefinition Definition { get; }
    public ItemPalette ItemPalette { get; }

    /// <summary>
    /// The species' target choice from its <c>targeting</c> row (ADR §228), drawing its scan chance from this core's random; a species
    /// that chooses targets this way and has no row is a data error.
    /// </summary>
    public MobTargetSelector CreateTargetSelector(GroundMobBody body) => new(body, _players,
        Definition.Targeting ?? throw new InvalidDataException($"{MobDefinitions.ResourceName}: '{Definition.Name}' has no targeting."),
        EyeHeight, _random);

    /// <summary>The species' walking from its <c>movement</c> row (ADR §229); a species that walks and has no row is a data error.</summary>
    public MovementProfile Movement => Definition.Movement
        ?? throw new InvalidDataException($"{MobDefinitions.ResourceName}: '{Definition.Name}' has no movement.");

    /// <summary>How many cells tall the species' body is, from its pack collision box (ADR §231).</summary>
    public int BodyCells => GroundMobMovement.BodyCellsFor(Definition.CollisionBox.Height);

    /// <summary>The species' walking body, as tall as its collision box (ADR §231).</summary>
    public GroundMobBody CreateBody() => new(_world, _stores, BodyCells);

    /// <summary>
    /// The species' chase toward a player (ADR §229), stopping where its body touches the player's, along paths from its pack
    /// navigation (ADR §231) found by <paramref name="paths"/> (composition shares one between every species; a lone system gets its own).
    /// A species that chases and has no navigation row is a data error.
    /// </summary>
    public MobChase CreateChase(GroundMobBody body, PathFinder? paths = null)
    {
        var navigation = Definition.Navigation
            ?? throw new InvalidDataException($"{MobDefinitions.ResourceName}: '{Definition.Name}' has no navigation.");
        // The re-path timer draws from its own random, so the species' seeded draws (a shot's spread) stay as they were.
        var navigator = new MobNavigator(_world, _stores, body, paths ?? new PathFinder(_world), navigation, body.BodyCells, Movement.FollowRange,
            Random.Shared);
        return new(body, this, navigator);
    }

    public ActorReplication Replication { get; }

    /// <summary>Invoked when a matching <c>damage_sensor</c> trigger names an <c>on_damage.event</c> (for example <c>minecraft:become_charged</c>).</summary>
    public Action<EntityId, string, IReadOnlyList<Player.Player>>? OnSensorEvent { get; set; }

    /// <summary>Whether the mob is in its species' baby form (ADR §233).</summary>
    public bool IsBaby(EntityId id) => _stores.Babies.Has(id);

    /// <summary>The definition that applies to the mob: the baby's box for a baby (ADR §233), the species' otherwise.</summary>
    public MobDefinition DefinitionOf(EntityId id) => _babyDefinition is { } baby && IsBaby(id) ? baby : Definition;

    /// <summary>How clients are shown the mob (ADR §233): a baby with its scale and box, or the adult.</summary>
    public MobForm FormOf(EntityId id) => Definition.Baby is { } baby && IsBaby(id)
        ? new MobForm(true, baby.Scale, baby.CollisionBox.Width, baby.CollisionBox.Height)
        : default;

    /// <summary>
    /// Whether a new mob of the species is a baby: a draw against the pack's spawn chance (ADR §233). Spawning by <c>/summon</c> and by
    /// the natural spawner asks this, as BDS runs <c>minecraft:entity_spawned</c> for both.
    /// </summary>
    public bool RollsBaby(Random random) => Definition.Baby is { } baby && random.NextSingle() < baby.Chance;

    /// <summary>The mob's walking step a tick: the baby's own <c>minecraft:movement</c> for a baby, with the goal's multiplier (ADR §233).</summary>
    public float StepPerTick(EntityId id, MovementProfile movement) => Definition.Baby is { } baby && IsBaby(id)
        ? GroundMobMovement.WalkStepPerTick(baby.Speed * movement.SpeedMultiplier)
        : movement.StepPerTick;

    /// <summary>
    /// One tick of a baby's growing up (ADR §233): when its ticks run out it becomes the adult, and every peer that sees it is told.
    /// Nothing for an adult or a baby that never grows up.
    /// </summary>
    public void GrowUp(EntityId id, IReadOnlyList<Player.Player> online)
    {
        if (!_stores.Babies.Has(id)) return;
        ref var baby = ref _stores.Babies.GetRef(id);
        if (baby.GrowTicksLeft < 0 || --baby.GrowTicksLeft > 0) return;
        _stores.Babies.Remove(id);
        if (!_stores.Identities.TryGet(id, out var identity)) return;
        foreach (var peer in online)
            if (Replication.Viewers.Contains((identity.ActorUniqueId, peer.RuntimeId)))
                peer.Client.Entity.SendMobForm(identity.ActorRuntimeId, new MobForm(false, 1f, Definition.CollisionBox.Width, Definition.CollisionBox.Height));
    }

    /// <summary>Creates the actor with the components every species has; the caller adds its own state component.</summary>
    public EntityId Spawn(float x, float y, float z, bool baby = false)
    {
        var actorUniqueId = _players.AllocateRuntimeId();
        // CreateActor only returns null if AllocateRuntimeId ever produced a runtime id already in use, which it never
        // does by construction (EntityRuntimeTests prove the rollback path in isolation).
        var id = _stores.CreateActor(actorUniqueId, (ulong)actorUniqueId, x, y, z)
                 ?? throw new InvalidOperationException($"Duplicate actor runtime id allocated for a new {Definition.Name}.");
        _stores.Health.Set(id, new HealthComponent { State = new HealthState(Definition.MaxHealth) });
        if (_withVelocity) _stores.Velocities.Set(id, new Velocity()); // Y doubles as the gravity fall speed.
        _stores.Despawn.Set(id, new DespawnTracking());
        // Falcon's MeleeBoxAttackGoal starts with its whole cooldown to count down (ADR §230).
        if (Definition.Melee is { } melee) _stores.MeleeCooldowns.Set(id, new MeleeCooldown { TicksLeft = melee.CooldownTicks });
        if (Definition.Knockback is { } knockback) _stores.Knockbacks.Set(id, new Knockback { DecayPerTick = knockback.DecayPerTick });
        if (baby && Definition.Baby is { } form) _stores.Babies.Set(id, new Baby { GrowTicksLeft = form.GrowTicks });
        return id;
    }

    /// <summary>
    /// Players attacking this actor: consumes at most one reach-checked attack intent and applies the damage through the damage stages
    /// (ADR §225, §226), then <paramref name="tryApplyDamage"/> (the species' own, so its death and knockback consequences run).
    /// </summary>
    public void ApplyPlayerAttacks(
        EntityId id, IReadOnlyList<Player.Player> online, ulong currentTick,
        Func<EntityId, DamageSource, float, IReadOnlyList<Player.Player>, ulong, bool> tryApplyDamage) =>
        DamageableActorCombat.ApplyPlayerMeleeAttacks(id, _stores, online, DefinitionOf(id), ItemPalette, currentTick,
            (target, source, amount, peers, tick) => DamageDispatch.Staged(_stores, target, source, amount, peers, tick, tryApplyDamage));

    /// <summary>
    /// Pushes the actor away from (<paramref name="fromX"/>, <paramref name="fromZ"/>) at its species' knockback strength; the motion
    /// itself is <see cref="KnockbackSystem"/>'s. Nothing for a species with no knockback profile or full resistance.
    /// </summary>
    public void ApplyKnockback(EntityId id, float fromX, float fromZ)
    {
        if (Definition.Knockback is not { } profile) return;
        Push(id, fromX, fromZ, profile.EffectiveStrength);
    }

    /// <summary>
    /// Pushes the actor away from (<paramref name="fromX"/>, <paramref name="fromZ"/>) at <paramref name="force"/>, weakened by its
    /// species' knockback resistance as BDS's <c>knockBack</c> is: a shield that blocked its melee hit (ADR §227).
    /// </summary>
    public void ApplyKnockback(EntityId id, float fromX, float fromZ, float force)
    {
        if (Definition.Knockback is not { } profile) return;
        Push(id, fromX, fromZ, force * (1f - profile.Resistance));
    }

    private void Push(EntityId id, float fromX, float fromZ, float strength)
    {
        if (strength <= 0f) return;
        if (!_stores.Positions.TryGet(id, out var pos) || !_stores.Knockbacks.Has(id)) return;

        var dx = pos.X - fromX;
        var dz = pos.Z - fromZ;
        var lengthSquared = dx * dx + dz * dz;
        // Standing exactly on the source has no direction: push along +Z, as the zombie always did.
        var (nx, nz) = lengthSquared > 0.0001f ? (dx / MathF.Sqrt(lengthSquared), dz / MathF.Sqrt(lengthSquared)) : (0f, 1f);

        ref var push = ref _stores.Knockbacks.GetRef(id);
        push.X = nx * strength;
        push.Z = nz * strength;
    }

    /// <summary>Where the species' eyes are above its feet: 0.85 of its pack collision box height (ADR §216).</summary>
    public float EyeHeight => Definition.CollisionBox.Height * EyeHeightFraction;

    /// <summary>Where the mob's eyes are above its feet: the baby's box for a baby (ADR §233).</summary>
    public float EyeHeightOf(EntityId id) => DefinitionOf(id).CollisionBox.Height * EyeHeightFraction;

    /// <summary>The usual eye height of a body, as a fraction of its height.</summary>
    public const float EyeHeightFraction = 0.85f;

    /// <summary>The player's collision box (0.6 × 1.8), for reach checks against the body rather than its feet.</summary>
    public const float PlayerWidth = 0.6f;
    public const float PlayerHeight = 1.8f;

    /// <summary>
    /// The one melee attack on a player, Falcon's <c>MeleeBoxAttackGoal::_tryAttack</c> for every species whose definition has one (ADR §230),
    /// called once a tick while the species' attack goal runs:
    /// <list type="bullet">
    /// <item>the cooldown counts down by one each call, and is ready at zero (it starts full at spawn);</item>
    /// <item>the target must be in reach: the attacker's box, grown sideways by the pack's <c>horizontal_reach</c>, overlaps the player's;</item>
    /// <item>the attacker must be able to hit it: its eyes inside the player's box, or the player in sight (ADR §216) and within the
    /// pack's <c>melee_fov</c> of where it looks;</item>
    /// <item>then the cooldown restarts, the hit goes through the damage stages with the species' knockback, and every peer that sees the
    /// attacker sees it swing.</item>
    /// </list>
    /// Returns true when the hit landed, so a species can add its own consequence.
    /// </summary>
    public bool TryMeleeAttack(EntityId id, Player.Player target, ulong currentTick, IReadOnlyList<Player.Player> online)
    {
        if (Definition.Melee is not { } melee || !_stores.MeleeCooldowns.Has(id)) return false;
        if (!_stores.Positions.TryGet(id, out var pos) || !_stores.Identities.TryGet(id, out var identity)) return false;
        var inReach = InMeleeReach(pos, target, id);
        ref var cooldown = ref _stores.MeleeCooldowns.GetRef(id);
        var ready = true;
        if (cooldown.TicksLeft > 0) ready = --cooldown.TicksLeft == 0;
        if (!inReach || !ready || !CanHit(pos, target, melee.FieldOfView, EyeHeightOf(id))) return false;
        cooldown.TicksLeft = melee.CooldownTicks;

        var dx = target.PositionX - pos.X;
        var dz = target.PositionZ - pos.Z;
        var result = PlayerDamage.ApplyCore(
            target, _players, DamageSource.MeleeFrom(identity.ActorUniqueId), melee.Roll(_random), currentTick, dx, dz,
            new HitOrigin(pos.X, pos.Z), KnockbackOf(Definition));
        result.Conclude(online);
        if (!result.Applied) return false;

        foreach (var peer in online)
            if (Replication.Viewers.Contains((identity.ActorUniqueId, peer.RuntimeId)))
                peer.Client.Entity.SendAttackSwing(identity.ActorRuntimeId);
        // A shield took the hit (ADR §227): the mob swung and waits, is pushed back, and its hit's own effects do not follow.
        if (result.Outcome == PlayerDamageOutcome.Blocked)
        {
            PushedBackByShield(id, target);
            return false;
        }
        // The pack's attack effect (ADR §234), as Falcon's MobAttack::applyAttackEffect: not on a fatal hit, which cleared the effects.
        if (melee.Effect is { } effect && target.IsInGame && !target.IsDead)
            EffectSystem.Give(target, _players, effect.Type, effect.Amplifier, effect.DurationTicks, currentTick, online);
        return true;
    }

    /// <summary>A player's shield blocked this actor's melee hit: it is pushed back from them (ADR §227).</summary>
    public void PushedBackByShield(EntityId id, Player.Player blocker) =>
        ApplyKnockback(id, blocker.PositionX, blocker.PositionZ, ShieldSystem.KnockbackForce);

    /// <summary>
    /// Whether the player is in reach (ADR §230), Falcon's <c>MeleeBoxAttackGoal::isInReach</c>: the attacker's box grown sideways (not
    /// upward) by the pack's <c>horizontal_reach</c> overlaps the player's 0.6 × 1.8 body, strictly on every face. A player on a pillar
    /// above the attacker's head is out of reach (ADR §216).
    /// </summary>
    public bool InMeleeReach(Position pos, Player.Player target, EntityId? id = null)
    {
        if (Definition.Melee is not { } melee) return false;
        var (width, height) = (id is { } mob ? DefinitionOf(mob) : Definition).CollisionBox;
        var reach = Geometry.Aabb.FromCenterSize(pos.X, pos.Y, pos.Z, width, height).Expand(melee.HorizontalReach, 0f, melee.HorizontalReach);
        return reach.Intersects(PlayerBody(target));
    }

    /// <summary>
    /// Falcon's <c>MeleeBoxAttackGoal::_canHit</c> (ADR §230): eyes already inside the player's body hit with no other check; otherwise the
    /// player must be in sight (ADR §216) and the centre of its body within <paramref name="fieldOfView"/> degrees of where the attacker
    /// looks. Zenith's mobs turn only by yaw, and their look control keeps the head level with the target, so the angle is the yaw's.
    /// </summary>
    private bool CanHit(Position pos, Player.Player target, float fieldOfView, float eyeHeight)
    {
        var eyeY = pos.Y + eyeHeight;
        if (PlayerBody(target).Contains(pos.X, eyeY, pos.Z)) return true;
        if (!LineOfSight.IsClear(_world, pos.X, eyeY, pos.Z, target.PositionX, target.PositionY + World.Blocks.PlayerEyeHeight, target.PositionZ))
            return false;
        var dx = target.PositionX - pos.X;
        var dz = target.PositionZ - pos.Z;
        if (dx * dx + dz * dz < 0.0001f) return true;
        return MathF.Abs(LookMath.ShortestYawDelta(pos.Yaw, LookMath.YawTowards(dx, dz))) < fieldOfView;
    }

    /// <summary>The push the species' landed melee hit gives a player: its pack <c>apply_knockback_rules</c> preset (ADR §230), else the usual.</summary>
    private static PlayerKnockback? KnockbackOf(MobDefinition definition) =>
        definition.KnockbackRules is { } rules ? new PlayerKnockback(rules.HorizontalPower, rules.Lift) : null;

    private static Geometry.Aabb PlayerBody(Player.Player target) =>
        Geometry.Aabb.FromCenterSize(target.PositionX, target.PositionY, target.PositionZ, PlayerWidth, PlayerHeight);

    /// <summary>
    /// Applies damage; on a kill, drops the loot, credits the experience, tells every peer who saw the actor and destroys it.
    /// <paramref name="onPeerRemoved"/> runs for each of those peers after the pose cache was cleared (a species that must send
    /// something more on death, like a minecart's rider link).
    /// </summary>
    public bool TryApplyDamage(
        EntityId id, DamageSource source, float amount, IReadOnlyList<Player.Player> online, ulong currentTick,
        Action<Player.Player>? onPeerRemoved = null)
    {
        if (Definition.Sensors.Count > 0 && !_stores.Corpses.Has(id) && _stores.Positions.TryGet(id, out var sensorPos))
        {
            var context = new FilterContext(
                _world, (int)MathF.Floor(sensorPos.X), (int)MathF.Floor(sensorPos.Y), (int)MathF.Floor(sensorPos.Z),
                worldTime: 0, Definition.TypeFamilies, source.AttackerFamilies);
            foreach (var trigger in Definition.Sensors)
            {
                if (!trigger.MatchesCause(source.Cause) || !trigger.Filter.Matches(context)) continue;
                if (trigger.Event is { } eventName) OnSensorEvent?.Invoke(id, eventName, online);
                if (!trigger.DealsDamage) return false;
                break;
            }
        }

        // Read before combat destroys the actor: the pose cache is cleared by unique id even after the identity is gone.
        var hasIdentity = _stores.Identities.TryGet(id, out var identity);
        long? actorUniqueId = hasIdentity ? identity.ActorUniqueId : null;
        // A baby drops its form's loot and experience (ADR §233); read before combat destroys the actor.
        var isBaby = Definition.Baby is not null && IsBaby(id);
        var experience = isBaby ? Definition.Baby!.RollKillExperience(_random) : Definition.RollKillExperience(_random);
        var applied = DamageableActorCombat.TryApplyDamage(
            id, _stores, source, amount, online, _world, _players, Replication.Viewers, isBaby ? _babyLoot! : _loot, _random, experience, ItemPalette,
            Definition.Name, currentTick,
            destroyActor: killed =>
            {
                if (_stores.Identities.TryGet(killed, out var dying))
                    _stores.DestroyActor(dying.ActorRuntimeId, killed);
            },
            onDeathReplicatedToPeer: peer =>
            {
                if (actorUniqueId is { } unique) Replication.Forget(unique, peer);
                Replication.RemovalCount++;
                onPeerRemoved?.Invoke(peer);
            },
            Definition.DeathAnimationTicks,
            leaveCorpse: hasIdentity
                ? viewers => _stores.LeaveCorpse(identity, viewers, currentTick, Definition.DeathAnimationTicks)
                : null);

        // A hit that left the actor alive pushes it away from whoever dealt it (a player's melee, an arrow's shooter).
        if (applied && _stores.Entities.IsAlive(id) && source.OwnerRuntimeId is { } ownerId && _players.GetByRuntimeId(ownerId) is { } attacker)
            ApplyKnockback(id, attacker.PositionX, attacker.PositionZ);
        return applied;
    }
}
