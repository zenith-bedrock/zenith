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
        Replication = ActorReplication.ForMob(stores, definition.Kind, trackPoses);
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

    /// <summary>The species' chase toward a player (ADR §229), stopping where its body touches the player's.</summary>
    public MobChase CreateChase(GroundMobBody body) => new(body, Movement, (Definition.CollisionBox.Width + PlayerWidth) * 0.5f);

    public ActorReplication Replication { get; }

    /// <summary>Invoked when a matching <c>damage_sensor</c> trigger names an <c>on_damage.event</c> (for example <c>minecraft:become_charged</c>).</summary>
    public Action<EntityId, string, IReadOnlyList<Player.Player>>? OnSensorEvent { get; set; }

    /// <summary>Creates the actor with the components every species has; the caller adds its own state component.</summary>
    public EntityId Spawn(float x, float y, float z)
    {
        var actorUniqueId = _players.AllocateRuntimeId();
        // CreateActor only returns null if AllocateRuntimeId ever produced a runtime id already in use, which it never
        // does by construction (EntityRuntimeTests prove the rollback path in isolation).
        var id = _stores.CreateActor(actorUniqueId, (ulong)actorUniqueId, x, y, z)
                 ?? throw new InvalidOperationException($"Duplicate actor runtime id allocated for a new {Definition.Name}.");
        _stores.Health.Set(id, new HealthComponent { State = new HealthState(Definition.MaxHealth) });
        if (_withVelocity) _stores.Velocities.Set(id, new Velocity()); // Y doubles as the gravity fall speed.
        _stores.Despawn.Set(id, new DespawnTracking());
        if (Definition.Melee is not null) _stores.MeleeCooldowns.Set(id, new MeleeCooldown());
        if (Definition.Knockback is { } knockback) _stores.Knockbacks.Set(id, new Knockback { DecayPerTick = knockback.DecayPerTick });
        return id;
    }

    /// <summary>
    /// Players attacking this actor: consumes at most one reach-checked attack intent and applies the damage through the damage stages
    /// (ADR §225, §226), then <paramref name="tryApplyDamage"/> (the species' own, so its death and knockback consequences run).
    /// </summary>
    public void ApplyPlayerAttacks(
        EntityId id, IReadOnlyList<Player.Player> online, ulong currentTick,
        Func<EntityId, DamageSource, float, IReadOnlyList<Player.Player>, ulong, bool> tryApplyDamage) =>
        DamageableActorCombat.ApplyPlayerMeleeAttacks(id, _stores, online, Definition, ItemPalette, currentTick,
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

    /// <summary>The usual eye height of a body, as a fraction of its height.</summary>
    public const float EyeHeightFraction = 0.85f;

    /// <summary>The player's collision box (0.6 × 1.8), for reach checks against the body rather than its feet.</summary>
    public const float PlayerWidth = 0.6f;
    public const float PlayerHeight = 1.8f;

    /// <summary>True when the species' melee attack is off cooldown.</summary>
    public bool IsMeleeReady(EntityId id, ulong currentTick) =>
        _stores.MeleeCooldowns.TryGet(id, out var cooldown) && currentTick >= cooldown.NextAttackTick;

    /// <summary>Delays the next melee attack by <paramref name="ticks"/> (a species that spends its turn on something else, like a teleport).</summary>
    public void DelayMelee(EntityId id, ulong currentTick, int ticks)
    {
        if (_stores.MeleeCooldowns.Has(id)) _stores.MeleeCooldowns.GetRef(id).NextAttackTick = currentTick + (ulong)ticks;
    }

    /// <summary>
    /// The one melee attack on a player, for every species whose definition has one: off cooldown, the player's body within the
    /// species' reach of the attacker's centre in 3D and in sight (ADR §216), then damage with knockback away from the attacker, the
    /// cooldown, and the swing animation to every peer that sees the attacker. Returns true when the hit landed, so a species can add
    /// its own consequence (spider poison).
    /// </summary>
    public bool TryMeleeAttack(EntityId id, Player.Player target, ulong currentTick, IReadOnlyList<Player.Player> online)
    {
        if (Definition.Melee is not { } melee || !IsMeleeReady(id, currentTick)) return false;
        if (!_stores.Positions.TryGet(id, out var pos) || !_stores.Identities.TryGet(id, out var identity)) return false;
        if (!InMeleeReach(pos, target, melee.Reach)) return false;
        if (!LineOfSight.IsClear(_world, pos.X, pos.Y + EyeHeight, pos.Z,
                target.PositionX, target.PositionY + World.Blocks.PlayerEyeHeight, target.PositionZ))
            return false;
        var dx = target.PositionX - pos.X;
        var dz = target.PositionZ - pos.Z;

        var result = PlayerDamage.ApplyCore(
            target, _players, DamageSource.MeleeFrom(identity.ActorUniqueId), melee.Roll(_random), currentTick, dx, dz,
            new HitOrigin(pos.X, pos.Z));
        result.Conclude(online);
        if (!result.Applied) return false;

        DelayMelee(id, currentTick, melee.CooldownTicks);
        foreach (var peer in online)
            if (Replication.Viewers.Contains((identity.ActorUniqueId, peer.RuntimeId)))
                peer.Client.Entity.SendAttackSwing(identity.ActorRuntimeId);
        // A shield took the hit (ADR §227): the mob swung and waits, is pushed back, and its hit's own effects do not follow.
        if (result.Outcome == PlayerDamageOutcome.Blocked)
        {
            PushedBackByShield(id, target);
            return false;
        }
        return true;
    }

    /// <summary>A player's shield blocked this actor's melee hit: it is pushed back from them (ADR §227).</summary>
    public void PushedBackByShield(EntityId id, Player.Player blocker) =>
        ApplyKnockback(id, blocker.PositionX, blocker.PositionZ, ShieldSystem.KnockbackForce);

    /// <summary>Whether the player's body is within <paramref name="reach"/> of the attacker's centre, in 3D (ADR §216).</summary>
    public bool InMeleeReach(Position pos, Player.Player target, float reach)
    {
        var body = Geometry.Aabb.FromCenterSize(target.PositionX, target.PositionY, target.PositionZ, PlayerWidth, PlayerHeight);
        return body.DistanceSquaredTo(pos.X, pos.Y + Definition.CollisionBox.Height * 0.5f, pos.Z) <= reach * reach;
    }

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
        var applied = DamageableActorCombat.TryApplyDamage(
            id, _stores, source, amount, online, _world, _players, Replication.Viewers, _loot, _random, Definition.RollKillExperience(_random), ItemPalette,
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
