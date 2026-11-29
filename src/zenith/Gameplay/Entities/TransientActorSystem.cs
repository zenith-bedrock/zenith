using Zenith.Ecs;
using Zenith.Gameplay.Ports;
using Zenith.Gameplay.Runtime;
using Zenith.Gameplay.Survival;
using Zenith.Player;

namespace Zenith.Gameplay.Entities;

/// <summary>Static descriptor for a short-lived non-AI actor (BDS <c>lightning_bolt</c>, <c>area_effect_cloud</c>).</summary>
readonly record struct TransientActorDescriptor(
    TransientActorKind Kind,
    string Identifier,
    IReadOnlyList<string> TypeFamilies,
    int LifetimeTicks)
{
    private static readonly string[] LightningFamilies = ["lightning"];

    public static TransientActorDescriptor LightningBolt => new(
        TransientActorKind.LightningBolt,
        "minecraft:lightning_bolt",
        LightningFamilies,
        LifetimeTicks: 20);

    public static TransientActorDescriptor AreaEffectCloud(int durationTicks = 600) => new(
        TransientActorKind.AreaEffectCloud,
        "minecraft:area_effect_cloud",
        [],
        LifetimeTicks: durationTicks);
}

/// <summary>Port through which blocks, items, projectiles, and weather spawn short-lived non-AI actors without naming concrete species systems.</summary>
interface ITransientActorSpawner
{
    EntityId Spawn(in TransientActorDescriptor descriptor, float x, float y, float z, IReadOnlyList<Player.Player> online);

    EntityId SpawnAreaEffectCloud(
        float x,
        float y,
        float z,
        IReadOnlyList<EffectSpec> effects,
        IReadOnlyList<Player.Player> online,
        float initialRadius = 3f,
        int durationTicks = 600,
        int reapplicationDelayTicks = 40);
}

/// <summary>
/// Generic lifecycle owner for non-AI transient actors (plan 005 phase G): <c>minecraft:lightning_bolt</c> and
/// <c>minecraft:area_effect_cloud</c>. Replicates spawns and despawns through <see cref="ActorReplication"/> and advances
/// lifetime and lingering-cloud radius/reapplication rules on the tick.
/// </summary>
[GameSystem("transient-actor")]
sealed class TransientActorSystem : IGameSystem, ITransientActorSpawner
{
    public const int CloudGraceTicks = 10;
    public const int CloudPulseEveryTicks = 10;
    public const float CloudRadiusTickGrowth = -0.005f;
    public const float CloudRadiusOnUse = -0.5f;
    public const float CloudMinRadius = 0.5f;

    private struct TransientState
    {
        public TransientActorDescriptor Descriptor;
        public int AgeTicks;
        public IReadOnlyList<EffectSpec>? CloudEffects;
        public float CloudRadius;
        public int ReapplicationDelayTicks;
        public Dictionary<long, int>? PlayerCooldownUntilAge;
        public Dictionary<EntityId, int>? MobCooldownUntilAge;
    }

    private readonly PlayerManager _players;
    private readonly EntityRuntime _stores;
    private readonly LivingBodies? _bodies;
    private readonly ComponentStore<TransientState> _transients;
    private readonly ActorReplication _replication;
    private readonly List<EntityId> _tickScratch = [];

    public TransientActorSystem(PlayerManager players, EntityRuntime stores, LivingBodies? bodies = null)
    {
        _players = players;
        _stores = stores;
        _bodies = bodies;
        _transients = new ComponentStore<TransientState>(stores.Entities);
        _replication = new ActorReplication(
            stores,
            (entity, id, identity, pos) =>
            {
                var kind = _transients.TryGet(id, out var state) ? state.Descriptor.Kind : TransientActorKind.LightningBolt;
                entity.SendAddTransientActor(kind, identity.ActorUniqueId, identity.ActorRuntimeId, pos.X, pos.Y, pos.Z);
            },
            trackPoses: false);
    }

    internal IReadOnlyList<EntityId> Actors => _transients.Entities;

    public float RadiusOf(EntityId id) => _transients.TryGet(id, out var state) ? state.CloudRadius : 0f;

    public EntityId Spawn(in TransientActorDescriptor descriptor, float x, float y, float z, IReadOnlyList<Player.Player> online)
    {
        var uniqueId = _players.AllocateRuntimeId();
        var id = _stores.CreateActor(uniqueId, (ulong)uniqueId, x, y, z)
                 ?? throw new InvalidOperationException($"Duplicate actor runtime id allocated for {descriptor.Identifier}.");
        _transients.Set(id, new TransientState
        {
            Descriptor = descriptor,
            AgeTicks = 0,
        });
        _replication.ReconcileAll(id, online);
        return id;
    }

    public EntityId SpawnAreaEffectCloud(
        float x,
        float y,
        float z,
        IReadOnlyList<EffectSpec> effects,
        IReadOnlyList<Player.Player> online,
        float initialRadius = 3f,
        int durationTicks = 600,
        int reapplicationDelayTicks = 40)
    {
        var hasInstant = false;
        foreach (var spec in effects)
        {
            if (EffectTable.Default.Of(spec.Type).Instant is not null)
            {
                hasInstant = true;
                break;
            }
        }

        var descriptor = TransientActorDescriptor.AreaEffectCloud(durationTicks);
        var uniqueId = _players.AllocateRuntimeId();
        var id = _stores.CreateActor(uniqueId, (ulong)uniqueId, x, y, z)
                 ?? throw new InvalidOperationException($"Duplicate actor runtime id allocated for {descriptor.Identifier}.");
        _transients.Set(id, new TransientState
        {
            Descriptor = descriptor,
            AgeTicks = 0,
            CloudEffects = effects,
            CloudRadius = initialRadius,
            ReapplicationDelayTicks = hasInstant ? 0 : reapplicationDelayTicks,
            PlayerCooldownUntilAge = [],
            MobCooldownUntilAge = [],
        });
        _replication.ReconcileAll(id, online);
        return id;
    }

    public void Tick(GameClock clock, IReadOnlyList<Player.Player> online)
    {
        _replication.BeginTick(online);
        _tickScratch.Clear();
        _tickScratch.AddRange(_transients.Entities);

        foreach (var id in _tickScratch)
        {
            if (!_stores.Entities.IsAlive(id)) continue;
            _replication.Reconcile(id, online);
            Advance(id, online, clock.CurrentTick);
        }

        _replication.Prune(_transients.Entities, online);
    }

    private void Advance(EntityId id, IReadOnlyList<Player.Player> online, ulong currentTick)
    {
        if (!_transients.TryGet(id, out var snapshot)) return;

        ref var state = ref _transients.GetRef(id);
        var age = ++state.AgeTicks;
        if (age >= state.Descriptor.LifetimeTicks)
        {
            Remove(id, online);
            return;
        }

        if (state.Descriptor.Kind != TransientActorKind.AreaEffectCloud || state.CloudEffects is not { Count: > 0 } effects)
            return;

        if (age < CloudGraceTicks) return;

        state.CloudRadius += CloudRadiusTickGrowth;
        if (state.CloudRadius < CloudMinRadius)
        {
            Remove(id, online);
            return;
        }

        if (age % CloudPulseEveryTicks != 0) return;
        if (!_stores.Positions.TryGet(id, out var cloudPos)) return;

        PulseCloud(id, cloudPos, effects, age, online, currentTick);
    }

    private void PulseCloud(
        EntityId cloudId,
        Position cloudPos,
        IReadOnlyList<EffectSpec> effects,
        int age,
        IReadOnlyList<Player.Player> online,
        ulong currentTick)
    {
        ref var state = ref _transients.GetRef(cloudId);
        var playerCooldowns = state.PlayerCooldownUntilAge!;
        var mobCooldowns = state.MobCooldownUntilAge!;
        var delay = state.ReapplicationDelayTicks;
        var radius = state.CloudRadius;

        foreach (var player in online)
        {
            if (!player.IsInGame || player.IsDead) continue;
            if (playerCooldowns.TryGetValue(player.RuntimeId, out var until) && age < until) continue;
            if (!WithinCloud(cloudPos, radius, player.PositionX, player.PositionY, player.PositionZ)) continue;

            foreach (var spec in effects)
            {
                var ticks = EffectTable.Default.Of(spec.Type).Instant is not null ? 0 : Math.Max(1, spec.DurationTicks / 4);
                EffectSystem.Give(player, _players, spec.Type, spec.Amplifier, ticks, currentTick, online);
            }

            if (delay > 0) playerCooldowns[player.RuntimeId] = age + delay;
            radius += CloudRadiusOnUse;
            if (radius <= CloudMinRadius)
            {
                Remove(cloudId, online);
                return;
            }
        }

        if (_bodies is not null)
        {
            foreach (var mobId in _stores.Actors.Near(cloudPos.X, cloudPos.Z, radius + 1f, currentTick))
            {
                if (_stores.Corpses.Has(mobId) || !_stores.Positions.TryGet(mobId, out var mobPos)) continue;
                if (mobCooldowns.TryGetValue(mobId, out var until) && age < until) continue;
                if (!WithinCloud(cloudPos, radius, mobPos.X, mobPos.Y, mobPos.Z)) continue;

                foreach (var spec in effects)
                {
                    var ticks = EffectTable.Default.Of(spec.Type).Instant is not null ? 0 : Math.Max(1, spec.DurationTicks / 4);
                    EffectSystem.Give(_bodies.Mob(mobId), spec.Type, spec.Amplifier, ticks, currentTick, online);
                }

                if (delay > 0) mobCooldowns[mobId] = age + delay;
                radius += CloudRadiusOnUse;
                if (radius <= CloudMinRadius)
                {
                    Remove(cloudId, online);
                    return;
                }
            }
        }

        if (_transients.Has(cloudId))
            _transients.GetRef(cloudId).CloudRadius = radius;
    }

    private static bool WithinCloud(Position cloud, float radius, float x, float y, float z)
    {
        if (y < cloud.Y - 0.5f || y > cloud.Y + 2f) return false;
        var dx = x - cloud.X;
        var dz = z - cloud.Z;
        return dx * dx + dz * dz <= radius * radius;
    }

    private void Remove(EntityId id, IReadOnlyList<Player.Player> online)
    {
        if (!_stores.Entities.IsAlive(id) || !_stores.Identities.TryGet(id, out var identity)) return;
        _replication.Retire(id, online);
        _stores.DestroyActor(identity.ActorRuntimeId, id);
    }
}
