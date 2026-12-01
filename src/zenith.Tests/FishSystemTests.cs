using Zenith.Ecs;
using Zenith.Player;
using Zenith.World;
using Xunit;
using Zenith.Gameplay.Entities;
using Zenith.Gameplay.Survival;

namespace Zenith.Tests;

/// <summary>
/// Phase XX, Priority 2 — second non-ground-navigation mob: 3D wander like Bat's, but validity
/// requires the destination cell to BE water, a third distinct movement rule. See FishSystem's
/// doc comment and docs/history/phases/phase-xx-runtime-relationships-findings.md.
/// ECS-authoritative since the Creeper/Enderman/Golem/Fish migration (ADR §132).
/// </summary>
public sealed class FishSystemTests
{
    private static Position Pos(FishSystem system, EntityId id)
    {
        Assert.True(system.Stores.Positions.TryGet(id, out var pos));
        return pos;
    }

    private static HealthState Health(FishSystem system, EntityId id)
    {
        Assert.True(system.Stores.Health.TryGet(id, out var health));
        return health.State;
    }

    [Fact]
    public void Fish_wanders_within_water_but_never_leaves_it()
    {
        var fx = new IntentTestFixture();
        var player = fx.AddInGamePlayer("distant-angler");
        player.PositionX = 1000;
        player.PositionZ = 1000;
        var world = fx.World;
        var y = Blocks.FlatSpawnY;
        for (var x = -2; x <= 2; x++)
            for (var z = -2; z <= 2; z++)
                for (var dy = -1; dy <= 1; dy++)
                    world.SetBlock(x, y + dy, z, Blocks.Water);
        var system = new FishSystem(world, fx.Players, new EntityRuntime(), fx.Context.ItemPalette, new Random(1));
        var id = system.SpawnFish(0, y, 0);

        var start = Pos(system, id);
        for (var i = 0; i < 200; i++)
        {
            system.Tick(fx.Clock, fx.Players.Online);
            var pos = Pos(system, id);
            Assert.Equal(Blocks.Water, world.GetBlock((int)MathF.Floor(pos.X), (int)MathF.Floor(pos.Y), (int)MathF.Floor(pos.Z)));
        }

        var end = Pos(system, id);
        Assert.True(end.X != start.X || end.Y != start.Y || end.Z != start.Z);
    }

    /// <summary>
    /// Phase XXIX regression: FishSystem never calls <see cref="GroundMobMovement"/> — it stays on
    /// its own water-occupancy rule (<c>TrySwim</c>) — so the ground-locomotion resolver and
    /// gravity model must have zero effect on fish movement.
    /// </summary>
    [Fact]
    public void Fish_water_behavior_is_not_broken()
    {
        var fx = new IntentTestFixture();
        var player = fx.AddInGamePlayer("angler");
        player.PositionX = 1000;
        player.PositionZ = 1000;
        var world = fx.World;
        var y = Blocks.FlatSpawnY;
        for (var x = -2; x <= 2; x++)
            for (var z = -2; z <= 2; z++)
                for (var dy = -1; dy <= 1; dy++)
                    world.SetBlock(x, y + dy, z, Blocks.Water);
        var system = new FishSystem(world, fx.Players, new EntityRuntime(), fx.Context.ItemPalette, new Random(3));
        var id = system.SpawnFish(0, y, 0);

        for (var i = 0; i < 100; i++)
        {
            system.Tick(fx.Clock, fx.Players.Online);
            var pos = Pos(system, id);
            Assert.Equal(Blocks.Water, world.GetBlock((int)MathF.Floor(pos.X), (int)MathF.Floor(pos.Y), (int)MathF.Floor(pos.Z)));
        }
    }

    [Fact]
    public void Fish_never_attacks_or_damages_a_nearby_player()
    {
        var fx = new IntentTestFixture();
        var player = fx.AddInGamePlayer("bystander");
        fx.World.SetBlock(
            (int)MathF.Floor(player.PositionX), (int)player.PositionY, (int)MathF.Floor(player.PositionZ), Blocks.Water);
        var system = new FishSystem(fx.World, fx.Players, new EntityRuntime(), fx.Context.ItemPalette, new Random(2));
        system.SpawnFish(player.PositionX + 0.5f, player.PositionY, player.PositionZ);

        for (var i = 0; i < 100; i++)
            system.Tick(fx.Clock, fx.Players.Online);

        Assert.Equal(20f, player.Health);
        Assert.False(player.IsDead);
    }

    [Fact]
    public void Melee_kill_drops_cod_and_awards_experience()
    {
        var fx = new IntentTestFixture();
        var player = fx.AddInGamePlayer("fisher");
        Assert.True(player.Inventory.TrySetItem(0, fx.Context.ItemPalette.Require("minecraft:diamond_sword"), 1));
        var system = new FishSystem(fx.World, fx.Players, new EntityRuntime(), fx.Context.ItemPalette);
        var id = system.SpawnFish(player.PositionX + 1, player.PositionY, player.PositionZ);

        player.Intents.SubmitAttackIntent();
        system.Tick(fx.Clock, fx.Players.Online); // 3 health / 4 damage-per-hit — one hit kills

        Assert.Empty(system.Fish);
        Assert.False(system.Stores.Entities.IsAlive(id));
        var drops = fx.World.FloorDrops.Snapshot();
        var cod = Assert.Single(drops, drop => drop.Id.IsItem && drop.Id.Value == fx.Context.ItemPalette.Require("minecraft:cod"));
        Assert.Equal(1, cod.Count);
        LootAssert.OnlyWhatTheTableAwards(fx.World, fx.Context.ItemPalette, "fish");
        IntentTestHelpers.CollectOrbs(fx);
        Assert.InRange(player.ExperiencePoints, 1, 3); // the pack rolls 1 to 3 for a cod
    }

    [Fact]
    public void A_fish_with_no_player_ever_nearby_despawns_after_the_window_elapses()
    {
        var fx = new IntentTestFixture();
        var player = fx.AddInGamePlayer("distant-angler");
        player.PositionX = 1000;
        player.PositionZ = 1000;
        var system = new FishSystem(fx.World, fx.Players, new EntityRuntime(), fx.Context.ItemPalette, new Random(1));
        var id = system.SpawnFish(0, Blocks.FlatSpawnY, 0);

        system.Tick(fx.Clock, fx.Players.Online);
        Assert.Equal(0, system.DespawnCount);

        fx.Clock.AdvanceBy((int)DespawnLifecycle.DefaultDespawnTicks);
        system.Tick(fx.Clock, fx.Players.Online);

        Assert.Equal(1, system.DespawnCount);
        Assert.False(system.Stores.Entities.IsAlive(id));
        Assert.Empty(system.Fish);
    }

    [Fact]
    public void NewInGamePlayerReceivesExistingFishReplication()
    {
        var fx = new IntentTestFixture();
        var first = fx.AddInGamePlayer("first");
        first.Chunks.Radius = 1;
        first.Chunks.RememberMany([(0, 0)]);
        var system = new FishSystem(fx.World, fx.Players, new EntityRuntime(), fx.Context.ItemPalette);
        system.SpawnFish(0, Blocks.FlatSpawnY, 0);
        system.Tick(fx.Clock, fx.Players.Online);
        var before = fx.Transport.Captured.Count;

        var second = fx.AddInGamePlayer("second");
        second.Chunks.Radius = 1;
        second.Chunks.RememberMany([(0, 0)]);
        system.Tick(fx.Clock, fx.Players.Online);
        foreach (var p in fx.Players.Online)
            p.Session.Transport.FlushOutgoing();

        Assert.True(fx.Transport.Captured.Count > before);
        Assert.True(first.IsInGame && second.IsInGame);
    }

    [Fact]
    public void Arrow_can_damage_a_fish_through_the_shared_dispatch()
    {
        var fx = new IntentTestFixture();
        var owner = fx.AddInGamePlayer("hunter");
        var stores = new EntityRuntime();
        var fish = new FishSystem(fx.World, fx.Players, stores, fx.Context.ItemPalette);
        var damage = new DamageDispatch();
        damage.Register(fish.Owns, fish.TryApplyDamage);
        var projectiles = new ProjectileSystem(fx.World, fx.Players, stores, damage, new PlayerSpatialIndex());
        var id = fish.SpawnFish(10f, 100f, 0f);
        fish.TryApplyDamage(id, DamageSource.Generic, 2f, fx.Players.Online, fx.Clock.CurrentTick); // a cod has 3 HP: one left, any arrow (at least 1) kills
        fx.Clock.AdvanceBy(11);

        projectiles.TrySpawnFromActor(owner.RuntimeId, 9.7f, 100f, 0f, 0.05f, 0f, 0f, fx.Players.Online);
        projectiles.Tick(fx.Clock, fx.Players.Online);

        Assert.False(stores.Entities.IsAlive(id)); // dispatch actually applied damage, not a silent no-op
        Assert.Empty(projectiles.Projectiles);
    }

    [Fact]
    public void Interacting_with_a_water_bucket_captures_fish_into_cod_bucket_without_loot_or_xp()
    {
        var fx = new IntentTestFixture();
        var player = fx.AddInGamePlayer("angler");
        var client = new RecordingClientChannel();
        player.AttachClient(client);
        player.Chunks.Radius = 2;
        player.Chunks.RememberMany([(0, 0)]);

        var waterBucket = StackId.FromItem(fx.Context.ItemPalette.Require(Zenith.Gameplay.Inventory.ItemNames.WaterBucket));
        var codBucket = StackId.FromItem(fx.Context.ItemPalette.Require(Zenith.Gameplay.Inventory.ItemNames.CodBucket));
        Assert.True(player.Inventory.TrySet(0, waterBucket, 1));

        var stores = new EntityRuntime();
        var fish = new FishSystem(fx.World, fx.Players, stores, fx.Context.ItemPalette);
        var id = fish.SpawnFish(player.PositionX + 1f, player.PositionY, player.PositionZ);
        Assert.True(stores.Identities.TryGet(id, out var identity));

        // First tick reconciles viewers so the player sees the fish.
        fish.Tick(fx.Clock, fx.Players.Online);
        Assert.Single(client.Of("SendAddMob"));

        player.Intents.SubmitInteractIntent(checked((long)identity.ActorRuntimeId));
        fish.Tick(fx.Clock, fx.Players.Online);

        Assert.Empty(fish.Fish);
        Assert.False(stores.Entities.IsAlive(id));
        Assert.Equal(codBucket, player.Inventory.Get(0).Id);
        Assert.Empty(fx.World.FloorDrops.Snapshot());
        Assert.Empty(fx.World.ExperienceOrbs.Active);
        Assert.Single(client.Of("SendRemoveActor"));
        Assert.Empty(client.Of("SendDeath"));
    }
}
