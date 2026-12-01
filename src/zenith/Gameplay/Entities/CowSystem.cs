using Zenith.Gameplay.Inventory;
using Zenith.Gameplay.Ports;
using Zenith.Ecs;
using Zenith.Gameplay.Runtime;
using Zenith.Player;
using Zenith.World;

using Zenith.Gameplay.Survival;
namespace Zenith.Gameplay.Entities;

/// <summary>
/// Phase XXII — fourth ECS-authoritative actor, and the first passive one. Position/Health/
/// ActorIdentity/DespawnTracking live in <see cref="EntityRuntime"/>'s shared component stores;
/// only <see cref="CowState"/> (wander heading/timer, breed cooldown) is feature-specific and owned
/// here. Combat/loot/XP bookkeeping goes through <see cref="DamageableActorCombat"/>, same as
/// Zombie/Minecart. Cow's AI wanders and never targets or attacks, so nothing here ever reads or
/// writes <c>Velocity.X</c>/<c>Velocity.Z</c> (unlike Zombie's knockback or Minecart's rolling
/// motion) — but Phase XXIX attaches the component anyway and reuses <c>Velocity.Y</c> as every
/// ground mob's gravity fall-speed, the same shared-data reuse <see cref="Velocity"/>'s own doc
/// comment describes.
/// </summary>
[GameSystem("cow")]
sealed class CowSystem : MobSystem<CowState>
{
    private const int MinWanderTicks = 40;
    private const int MaxWanderTicks = 100;
    private const float AttackDamage = 4f;

    // Phase XVI — proximity auto-breeding. Phase XVIII added a real player-feed trigger on top
    // (see TryHandleFeed) — the gap both this and Villager's trade were deferred for since Phase XVI.
    private const float BreedRadius = 2f;
    private const int BreedCooldownTicks = 1200; // 60s @ 20 TPS before either parent (or the calf) can breed again.
    /// <summary>A concrete, local population cap — not a general "mob limit" system (Phase XVI world-lifecycle probe).</summary>
    private const int MaxPopulation = 32;
    private const float InteractDistance = 2.25f;

    private readonly GroundMobBody _body;
    private readonly StackId _feedItem;
    private readonly StackId _emptyBucket;
    private readonly StackId _milkBucket;
    private readonly Random _random;

    internal long FeedCount { get; private set; }

    public CowSystem(World.World world, PlayerManager players, EntityRuntime stores, ItemPalette itemPalette, Random? random = null)
        : base(MobDefinitions.Cow, world, players, stores, itemPalette)
    {
        _body = new GroundMobBody(world, stores);
        _feedItem = StackId.FromItem(itemPalette.Require(ItemNames.Wheat));
        _emptyBucket = StackId.FromItem(itemPalette.Require(ItemNames.Bucket));
        _milkBucket = StackId.FromItem(itemPalette.Require(ItemNames.MilkBucket));
        _random = random ?? new Random();
    }

    internal IReadOnlyList<EntityId> Cows => Entities;
    internal ComponentStore<CowState> CowStates => States;

    internal long BirthCount { get; private set; }

    protected override void Think(EntityId id, GameClock clock, IReadOnlyList<Player.Player> online)
    {
        TryHandleFeed(id, online, clock);
        Wander(id, clock);
        _body.ApplyGravity(id);
    }

    protected override void AfterThinking(GameClock clock, IReadOnlyList<Player.Player> online) => TryBreed(clock);

    /// <summary>
    /// The feature-specific composition step every migrated actor needs on top of
    /// <see cref="EntityRuntime.CreateActor"/> — used by <see cref="SpawnCalf"/>.
    /// </summary>
    internal EntityId SpawnCow(float x, float y, float z) => SpawnWith(x, y, z);

    /// <summary>
    /// Proximity-only auto-breeding (Phase XVI): the calf is a baby that grows up (ADR §233). At most one birth per
    /// tick keeps this bounded and simple to reason about.
    /// </summary>
    private void TryBreed(GameClock clock)
    {
        if (States.Count >= MaxPopulation) return;
        var candidates = Entities;
        for (var i = 0; i < candidates.Count; i++)
        {
            var a = candidates[i];
            if (!States.TryGet(a, out var stateA) || clock.CurrentTick < stateA.BreedCooldownUntilTick) continue;
            if (!_stores.Positions.TryGet(a, out var posA)) continue;
            for (var j = i + 1; j < candidates.Count; j++)
            {
                var b = candidates[j];
                if (!States.TryGet(b, out var stateB) || clock.CurrentTick < stateB.BreedCooldownUntilTick) continue;
                if (!_stores.Positions.TryGet(b, out var posB)) continue;
                var dx = posA.X - posB.X;
                var dz = posA.Z - posB.Z;
                if (dx * dx + dz * dz > BreedRadius * BreedRadius) continue;

                stateA.BreedCooldownUntilTick = clock.CurrentTick + BreedCooldownTicks;
                stateB.BreedCooldownUntilTick = clock.CurrentTick + BreedCooldownTicks;
                States.Set(a, stateA);
                States.Set(b, stateB);
                SpawnCalf(posA, posB, clock);
                return;
            }
        }
    }

    private void SpawnCalf(Position parentA, Position parentB, GameClock clock)
    {
        var x = (parentA.X + parentB.X) / 2f;
        var z = (parentA.Z + parentB.Z) / 2f;
        var y = _world.SampleSpawnFeetY((int)MathF.Floor(x), (int)MathF.Floor(z));
        var id = Spawn(x, y, z, baby: true); // a calf, which grows up after the pack's ageable duration (ADR §233)
        ref var state = ref States.GetRef(id);
        state.BreedCooldownUntilTick = clock.CurrentTick + BreedCooldownTicks;
        BirthCount++;
    }

    /// <summary>
    /// Phase XVIII, Priority 1 — the second real consumer of
    /// <c>InventoryTransactionPacket.ActorInteract</c> (see VillagerSystem's trade for the first).
    /// Feeding wheat clears the cow's breed cooldown immediately rather than waiting out
    /// <see cref="BreedCooldownTicks"/>; <see cref="TryBreed"/> still owns whether/when a birth
    /// actually happens.
    /// </summary>
    private void TryHandleFeed(EntityId id, IReadOnlyList<Player.Player> online, GameClock clock)
    {
        if (!_stores.Positions.TryGet(id, out var pos)) return;
        var reachSquared = InteractDistance * InteractDistance;
        foreach (var player in online)
        {
            if (!player.IsInGame || player.IsDead) continue;
            var dx = pos.X - player.PositionX;
            var dz = pos.Z - player.PositionZ;
            if (dx * dx + dz * dz > reachSquared) continue;
            if (!_stores.Identities.TryGet(id, out var identity)) continue;
            if (!player.Intents.TryConsumeInteractIntent(checked((long)identity.ActorRuntimeId))) continue;

            if (TryMilk(player)) return;
            if (player.Inventory.TryConsume(_feedItem, 1))
            {
                player.Client.Inventory.SendInventoryContent(player.Inventory);
                player.World.Persistence.PersistInventory(player);
                ref var state = ref States.GetRef(id);
                state.BreedCooldownUntilTick = clock.CurrentTick;
                FeedCount++;
            }
            return; // At most one interact resolved per tick — the intent itself is already one-shot.
        }
    }

    /// <summary>An empty bucket in hand becomes a milk bucket (ADR §171); a stack of buckets gives up one and needs room for the milk.</summary>
    private bool TryMilk(Player.Player player)
    {
        var slot = player.SelectedHotbarSlot;
        var held = player.Inventory.Get(slot);
        if (held.IsEmpty || held.Id != _emptyBucket) return false;

        var snapshot = player.Inventory.CaptureSnapshot();
        if (held.Count == 1)
            player.Inventory.TrySet(slot, _milkBucket, 1);
        else
        {
            player.Inventory.TrySet(slot, held.Id, held.Count - 1);
            if (!player.Inventory.TryAdd(_milkBucket))
            {
                player.Inventory.RestoreSnapshot(snapshot);
                return false;
            }
        }

        player.Client.Inventory.SendInventoryContent(player.Inventory);
        player.World.Persistence.PersistInventory(player);
        return true;
    }

    /// <summary>Peaceful AI: pick a random heading periodically, walk it, retry sooner if blocked.</summary>
    private void Wander(EntityId id, GameClock clock)
    {
        if (!States.TryGet(id, out var state)) return;
        if (clock.CurrentTick >= state.WanderChangeAtTick)
            PickNewHeading(id, clock);
        if (!States.TryGet(id, out state)) return;

        if (!_stores.Positions.TryGet(id, out var pos)) return;
        // The pack's movement × random_stroll's speed_multiplier, walked as Falcon walks it (ADR §229).
        var step = _mob.Movement.StepPerTick;
        var desiredX = pos.X + state.WanderDirectionX * step;
        var desiredZ = pos.Z + state.WanderDirectionZ * step;
        if (!_body.TryMove(id, desiredX, desiredZ))
        {
            ref var retryState = ref States.GetRef(id);
            retryState.WanderChangeAtTick = clock.CurrentTick; // blocked — choose a fresh heading next tick
            return;
        }

        // Turned smoothly toward the wander heading every tick (Phase XXIII), not snapped once when
        // PickNewHeading picks it — this is what makes a passive mob's rotation read as natural.
        ref var p = ref _stores.Positions.GetRef(id);
        var desiredYaw = LookMath.YawTowards(state.WanderDirectionX, state.WanderDirectionZ);
        p.Yaw = LookMath.MoveYawTowards(p.Yaw, desiredYaw, LookMath.DefaultMaxTurnDegreesPerTick);
    }

    private void PickNewHeading(EntityId id, GameClock clock)
    {
        var angle = _random.NextSingle() * MathF.PI * 2f;
        ref var state = ref States.GetRef(id);
        state.WanderDirectionX = MathF.Cos(angle);
        state.WanderDirectionZ = MathF.Sin(angle);
        state.WanderChangeAtTick = clock.CurrentTick + (ulong)_random.Next(MinWanderTicks, MaxWanderTicks);

    }
}
