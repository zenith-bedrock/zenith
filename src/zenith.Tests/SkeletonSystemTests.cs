using Zenith.Ecs;
using Zenith.Player;
using Zenith.World;
using Xunit;
using Zenith.Gameplay.Entities;
using Zenith.Gameplay.Survival;
using Zenith.Gameplay.WorldInteraction;

namespace Zenith.Tests;

public sealed class SkeletonSystemTests
{
    private static ProjectileSystem CreateProjectileSystem(IntentTestFixture fx, EntityRuntime stores) =>
        CreateProjectileSystem(fx, stores, out _);

    private static ProjectileSystem CreateProjectileSystem(IntentTestFixture fx, EntityRuntime stores, out PlayerSpatialIndex spatial)
    {
        var zombies = new ZombieSystem(fx.World, fx.Players, stores, fx.Context.ItemPalette);
        var minecarts = new MinecartSystem(fx.World, fx.Players, stores, fx.Context.ItemPalette);
        var damage = new DamageDispatch();
        damage.Register(zombies.Owns, zombies.TryApplyDamage);
        damage.Register(minecarts.Owns, minecarts.TryApplyDamage);
        spatial = new PlayerSpatialIndex();
        return new ProjectileSystem(fx.World, fx.Players, stores, damage, spatial);
    }

    private static HealthState Health(SkeletonSystem system, EntityId id)
    {
        Assert.True(system.Stores.Health.TryGet(id, out var health));
        return health.State;
    }

    [Fact]
    public void TargetInRange_spawnsProjectileOncePerRangedCooldown()
    {
        var fx = new IntentTestFixture();
        var target = fx.AddInGamePlayer("target");
        // On the floor: a skeleton spawned in the air falls, and range is 3D (ADR §216).
        target.PositionY = Blocks.FlatSpawnY;
        var stores = new EntityRuntime();
        var projectileSystem = CreateProjectileSystem(fx, stores);
        // ADR §228: a mob without a target scans with a 1 in 10 chance; every scan happens here, so it finds its target on the first tick.
        var system = new SkeletonSystem(fx.World, fx.Players, stores, projectileSystem, fx.Context.ItemPalette, ScriptedRandom.Scans());
        system.SpawnSkeleton(target.PositionX + 10, target.PositionY, target.PositionZ);

        fx.Clock.Advance();
        system.Tick(fx.Clock, fx.Players.Online);
        Assert.Single(system.Skeletons);
        Assert.Single(projectileSystem.Projectiles);

        // The pack's attack_interval: 3 seconds (ADR §221).
        for (var i = 0; i < MobDefinitions.Skeleton.Ranged!.IntervalMinTicks - 1; i++)
        {
            fx.Clock.Advance();
            system.Tick(fx.Clock, fx.Players.Online);
        }
        Assert.Single(projectileSystem.Projectiles);

        fx.Clock.Advance();
        system.Tick(fx.Clock, fx.Players.Online);
        Assert.Equal(2, projectileSystem.Projectiles.Count);
    }

    [Fact]
    public void MeleeDeath_rollsTheSkeletonTableExactlyOnce()
    {
        var fx = new IntentTestFixture();
        var player = fx.AddInGamePlayer("attacker");
        Assert.True(player.Inventory.TrySetItem(0, fx.Context.ItemPalette.Require("minecraft:diamond_sword"), 1));
        var stores = new EntityRuntime();
        var projectileSystem = CreateProjectileSystem(fx, stores);
        // ADR §228: a mob without a target scans with a 1 in 10 chance; every scan happens here, so it finds its target on the first tick.
        var system = new SkeletonSystem(fx.World, fx.Players, stores, projectileSystem, fx.Context.ItemPalette, ScriptedRandom.Scans(3));
        var id = system.SpawnSkeleton(player.PositionX + 1, player.PositionY, player.PositionZ);

        for (var i = 0; i < 5; i++)
        {
            player.Intents.SubmitAttackIntent();
            fx.Clock.AdvanceBy(11);
            system.Tick(fx.Clock, fx.Players.Online);
        }

        Assert.Empty(system.Skeletons);
        Assert.False(stores.Entities.IsAlive(id));
        LootAssert.OnlyWhatTheTableAwards(fx.World, fx.Context.ItemPalette, "skeleton");
        var loot = fx.World.FloorDrops.Snapshot().First(); // the seeded roll above always leaves at least one stack

        // The item entity is placed at the skeleton cell; move the player into its pickup AABB.
        player.PositionX = loot.Pos.X + 0.5f;
        player.PositionY = loot.Pos.Y;
        player.PositionZ = loot.Pos.Z + 0.5f;
        Assert.True(FloorDropSystem.IsWithinPickupReach(player, loot.Pos.X, loot.Pos.Y, loot.Pos.Z));

        var pickup = new FloorDropSystem(fx.World);
        for (var i = 0; i < FloorDropStore.DefaultPickupDelay; i++)
            pickup.Tick(fx.Clock, fx.Players.Online);

        Assert.Empty(fx.World.FloorDrops.Snapshot());
        Assert.Contains(
            Enumerable.Range(0, PlayerInventory.FullInventorySize).Select(player.Inventory.Get),
            slot => slot.Id == loot.Id && slot.Count == loot.Count);
    }

    /// <summary>
    /// Phase XXIII gave the skeleton a hand-set 5-block retreat. ADR §229: its keep-distance is the pack's ranged_attack, whose
    /// attack_range min is 0, so as Falcon's RangedAttackGoal it never backs away; a target seen for less than a second is followed.
    /// </summary>
    [Fact]
    public void A_player_close_by_is_not_backed_away_from_the_packs_minimum_radius_is_zero()
    {
        var fx = new IntentTestFixture();
        var player = fx.AddInGamePlayer("closer");
        player.PositionY = Blocks.FlatSpawnY;
        var stores = new EntityRuntime();
        var projectileSystem = CreateProjectileSystem(fx, stores);
        // ADR §228: a mob without a target scans with a 1 in 10 chance; every scan happens here, so it finds its target on the first tick.
        var system = new SkeletonSystem(fx.World, fx.Players, stores, projectileSystem, fx.Context.ItemPalette, ScriptedRandom.Scans());
        var id = system.SpawnSkeleton(player.PositionX + 3f, player.PositionY, player.PositionZ); // ADR §229: was inside the old 5-block retreat

        Assert.True(system.Stores.Positions.TryGet(id, out var before));
        var distanceBefore = MathF.Abs(before.X - player.PositionX);

        fx.Clock.Advance();
        system.Tick(fx.Clock, fx.Players.Online);

        Assert.True(system.Stores.Positions.TryGet(id, out var after));
        var distanceAfter = MathF.Abs(after.X - player.PositionX);
        Assert.Equal(distanceBefore - MobDefinitions.Skeleton.Movement!.StepPerTick, distanceAfter, 4);
    }

    [Fact]
    public void A_distant_player_beyond_the_attack_radius_pulls_the_skeleton_closer()
    {
        var fx = new IntentTestFixture();
        var player = fx.AddInGamePlayer("far");
        player.PositionY = Blocks.FlatSpawnY;
        var stores = new EntityRuntime();
        var projectileSystem = CreateProjectileSystem(fx, stores);
        // ADR §228: a mob without a target scans with a 1 in 10 chance; every scan happens here, so it finds its target on the first tick.
        var system = new SkeletonSystem(fx.World, fx.Players, stores, projectileSystem, fx.Context.ItemPalette, ScriptedRandom.Scans());
        // ADR §229: beyond the pack's attack_range 15, within the target range 16 (the old 10-block approach threshold is gone).
        var id = system.SpawnSkeleton(player.PositionX + 15.5f, player.PositionY, player.PositionZ);

        Assert.True(system.Stores.Positions.TryGet(id, out var before));
        var distanceBefore = MathF.Abs(before.X - player.PositionX);

        fx.Clock.Advance();
        system.Tick(fx.Clock, fx.Players.Online);

        Assert.True(system.Stores.Positions.TryGet(id, out var after));
        var distanceAfter = MathF.Abs(after.X - player.PositionX);
        Assert.Equal(distanceBefore - MobDefinitions.Skeleton.Movement!.StepPerTick, distanceAfter, 4);
    }

    /// <summary>
    /// ADR §229 (was: held at 7 blocks between the hand-set 5 and 10): as Falcon's RangedAttackGoal, a skeleton follows its target until
    /// it has seen it for target_in_sight_time (20 ticks), then stands within its attack_range and only turns to face it.
    /// </summary>
    [Fact]
    public void A_player_within_the_attack_radius_is_followed_until_seen_for_a_second_then_held()
    {
        var fx = new IntentTestFixture();
        var player = fx.AddInGamePlayer("banded");
        player.PositionY = Blocks.FlatSpawnY;
        var stores = new EntityRuntime();
        var projectileSystem = CreateProjectileSystem(fx, stores);
        // ADR §228: every scan happens here, so it finds its target on the first tick.
        var system = new SkeletonSystem(fx.World, fx.Players, stores, projectileSystem, fx.Context.ItemPalette, ScriptedRandom.Scans());
        var id = system.SpawnSkeleton(player.PositionX + 7f, player.PositionY, player.PositionZ);

        for (var tick = 1; tick < MobDefinitions.Skeleton.Ranged!.InSightTicks; tick++)
        {
            fx.Clock.Advance();
            system.Tick(fx.Clock, fx.Players.Online);
        }
        Assert.True(system.Stores.Positions.TryGet(id, out var followed));
        Assert.Equal(7f - 19 * MobDefinitions.Skeleton.Movement!.StepPerTick, followed.X - player.PositionX, 3);

        for (var tick = 0; tick < 40; tick++)
        {
            fx.Clock.Advance();
            system.Tick(fx.Clock, fx.Players.Online);
        }
        Assert.True(system.Stores.Positions.TryGet(id, out var held));
        Assert.Equal(followed.X, held.X, 4);
        Assert.Equal(followed.Z, held.Z, 4);
    }

    /// <summary>
    /// Phase XXIII-B real-client finding: "a bola de neve do esqueleto some antes de me atingir" —
    /// the shot previously launched with a flat +0.08 vertical velocity regardless of range, so
    /// against a constant per-tick gravity it fell several blocks short over any real shot distance
    /// and despawned into the ground well before reaching the target. This proves the ballistic-arc
    /// fix actually lands a hit at a real shot distance, not just that a projectile spawns.
    /// </summary>
    [Fact]
    public void A_ranged_shot_at_a_real_distance_actually_reaches_and_damages_the_target()
    {
        var fx = new IntentTestFixture();
        var target = fx.AddInGamePlayer("victim");
        target.PositionY = Blocks.FlatSpawnY; // on the floor: a skeleton spawned in the air falls, and range is 3D
        var stores = new EntityRuntime();
        var projectileSystem = CreateProjectileSystem(fx, stores, out var spatial);
        // A fixed seed: the pack's shot spreads by the difficulty (ADR §221).
        // ADR §228: a mob without a target scans with a 1 in 10 chance; every scan happens here, so it finds its target on the first tick.
        var system = new SkeletonSystem(fx.World, fx.Players, stores, projectileSystem, fx.Context.ItemPalette, ScriptedRandom.Scans(7));
        system.SpawnSkeleton(target.PositionX + 10f, target.PositionY, target.PositionZ);

        var initialHealth = target.Health;

        for (var i = 0; i < 60; i++)
        {
            fx.Clock.Advance();
            system.Tick(fx.Clock, fx.Players.Online);
            spatial.Rebuild(fx.Players.Online); // mirrors PlayerSpatialIndexSystem's tick-ordering role
            projectileSystem.Tick(fx.Clock, fx.Players.Online);
        }

        Assert.True(target.Health < initialHealth);
    }
}
