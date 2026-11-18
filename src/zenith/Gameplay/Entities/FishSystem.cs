using Zenith.Gameplay.Inventory;
using Zenith.Gameplay.Ports;
using Zenith.Ecs;
using Zenith.Gameplay.Runtime;
using Zenith.Player;
using Zenith.World;

using Zenith.Gameplay.Survival;
namespace Zenith.Gameplay.Entities;

/// <summary>
/// Phase XX, Priority 2 — second non-ground-navigation mob, and a third distinct movement-validity
/// rule (after <see cref="GroundMobMovement.TryMoveHorizontal"/> and Bat's bespoke flight clearance):
/// <see cref="TrySwim"/> requires the destination cell to BE water, not merely have air/support
/// nearby. Combat/loot/XP/despawn/replication all reuse <see cref="DamageableActorCombat"/>/
/// <see cref="DespawnLifecycle"/>/<see cref="ActorInterest"/> unmodified.
///
/// ECS-authoritative since this migration (see ADR §132, docs/adr/0132-migrate-creeper-enderman-golem-fish-onto-the-ecs-re.md): Position/
/// Health/ActorIdentity/DespawnTracking live in the shared <see cref="EntityRuntime"/> stores; only
/// <see cref="FishState"/> (wander heading) is feature-specific and owned here — same shape as
/// <see cref="SpiderState"/>. Being on <see cref="DamageDispatch"/> means arrows can hit a fish like any other actor.
/// </summary>
[GameSystem("fish")]
sealed class FishSystem : MobSystem<FishState>
{
    private const float SpawnOffsetX = 4f;
    private const float MovePerTick = 0.06f;
    private const int MinWanderTicks = 30;
    private const int MaxWanderTicks = 80;
    private const float InteractDistance = 4f;

    private readonly StackId _waterBucket;
    private readonly StackId _codBucket;
    private readonly Random _random;

    public FishSystem(World.World world, PlayerManager players, EntityRuntime stores, ItemPalette itemPalette, Random? random = null)
        : base(MobDefinitions.Fish, world, players, stores, itemPalette)
    {
        _waterBucket = StackId.FromItem(itemPalette.Require(ItemNames.WaterBucket));
        _codBucket = StackId.FromItem(itemPalette.Require(ItemNames.CodBucket));
        _random = random ?? new Random();
    }

    internal IReadOnlyList<EntityId> Fish => Entities;
    internal ComponentStore<FishState> FishStates => States;

    protected override void Think(EntityId id, GameClock clock, IReadOnlyList<Player.Player> online)
    {
        if (TryHandleScoop(id, online)) return;
        Wander(id, clock, online);
    }

    /// <summary>The feature-specific composition step every migrated actor needs on top of <see cref="EntityRuntime.CreateActor"/>.</summary>
    internal EntityId SpawnFish(float x, float y, float z) => SpawnWith(x, y, z);

    /// <summary>
    /// Interacting with a live fish while holding a water bucket captures it into a cod bucket and retires the actor
    /// cleanly (lifecycle removal: no death animation, loot or experience).
    /// </summary>
    private bool TryHandleScoop(EntityId id, IReadOnlyList<Player.Player> online)
    {
        if (!_stores.Positions.TryGet(id, out var pos) || !_stores.Identities.TryGet(id, out var identity)) return false;
        var reachSquared = InteractDistance * InteractDistance;
        foreach (var player in online)
        {
            if (!player.IsInGame || player.IsDead) continue;
            var dx = pos.X - player.PositionX;
            var dy = pos.Y - player.PositionY;
            var dz = pos.Z - player.PositionZ;
            if (dx * dx + dy * dy + dz * dz > reachSquared) continue;
            if (!player.Intents.TryConsumeInteractIntent(checked((long)identity.ActorRuntimeId))) continue;

            var slot = player.SelectedHotbarSlot;
            var held = player.Inventory.Get(slot);
            if (held.IsEmpty || held.Id != _waterBucket) return false;

            if (player.GameMode != GameMode.Creative)
            {
                var snapshot = player.Inventory.CaptureSnapshot();
                var swapped = held.Count == 1
                    ? player.Inventory.TrySet(slot, _codBucket, 1)
                    : player.Inventory.TrySet(slot, held.Id, held.Count - 1) && player.Inventory.TryAdd(_codBucket);
                if (!swapped)
                {
                    player.Inventory.RestoreSnapshot(snapshot);
                    return false;
                }

                player.Client.Inventory.SendInventoryContent(player.Inventory);
                player.Level.Persistence.PersistInventory(player);
            }

            _replication.Retire(id, online);
            _stores.DestroyActor(identity.ActorRuntimeId, id);
            return true;
        }

        return false;
    }

    /// <summary>3D wander, structurally identical to Bat's — the difference is entirely in <see cref="TrySwim"/>'s validity rule, not in how a heading is picked or walked.</summary>
    private void Wander(EntityId id, GameClock clock, IReadOnlyList<Player.Player> online)
    {
        ref var state = ref States.GetRef(id);
        if (clock.CurrentTick >= state.WanderChangeAtTick)
            PickNewHeading(id, clock);

        if (!_stores.Positions.TryGet(id, out var pos)) return;
        var desiredX = pos.X + state.WanderDirectionX * MovePerTick;
        var desiredY = pos.Y + state.WanderDirectionY * MovePerTick;
        var desiredZ = pos.Z + state.WanderDirectionZ * MovePerTick;
        if (TrySwim(id, desiredX, desiredY, desiredZ))
        {
            ref var p = ref _stores.Positions.GetRef(id);
            p.Yaw = LookMath.MoveYawTowards(p.Yaw, LookMath.YawTowards(state.WanderDirectionX, state.WanderDirectionZ), LookMath.DefaultMaxTurnDegreesPerTick);
        }
        else
            state.WanderChangeAtTick = clock.CurrentTick; // out of water — choose a fresh heading next tick
    }

    private void PickNewHeading(EntityId id, GameClock clock)
    {
        ref var state = ref States.GetRef(id);
        var yaw = _random.NextSingle() * MathF.PI * 2f;
        var horizontal = MathF.Cos(_random.NextSingle() * MathF.PI * 0.5f);
        state.WanderDirectionX = MathF.Cos(yaw) * horizontal;
        state.WanderDirectionZ = MathF.Sin(yaw) * horizontal;
        state.WanderDirectionY = (_random.NextSingle() * 2f - 1f) * (1f - horizontal);
        state.WanderChangeAtTick = clock.CurrentTick + (ulong)_random.Next(MinWanderTicks, MaxWanderTicks);
    }

    /// <summary>
    /// The third movement-validity rule (see this system's doc comment): the destination cell
    /// itself must BE water. No support requirement (unlike ground), no mere-air requirement
    /// (unlike flight) — occupancy of a specific block type is the entire rule.
    /// </summary>
    private bool TrySwim(EntityId id, float x, float y, float z)
    {
        var blockX = (int)MathF.Floor(x);
        var blockY = (int)MathF.Floor(y);
        var blockZ = (int)MathF.Floor(z);
        if (Blocks.FluidOf(_world.GetBlock(blockX, blockY, blockZ)) != FluidType.Water) return false;

        ref var p = ref _stores.Positions.GetRef(id);
        p.X = x;
        p.Y = y;
        p.Z = z;
        return true;
    }
}
