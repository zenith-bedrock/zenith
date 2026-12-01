using Xunit;
using Zenith.Ecs;
using Zenith.Gameplay.Entities;
using Zenith.Gameplay.Ports;
using Zenith.Gameplay.Survival;
using Zenith.World;

namespace Zenith.Tests;

/// <summary>
/// ADR §233: a species' baby form is its pack's baby component groups: spawned at the pack's chance, at the baby's speed and size, with
/// the baby's experience and drops, shown to clients as a baby, and growing up when the pack says it does.
/// </summary>
public sealed class BabyFormTests
{
    private const int Y = Blocks.FlatSpawnY;

    [Fact]
    public void The_baby_forms_are_the_packs()
    {
        // minecraft:zombie_baby: 425 + 75 of 10000 spawn weights, movement 0.35, collision box 0.98 x 1.96 at scale 0.5, 12 experience,
        // the zombie's loot, no ageable. minecraft:cow_baby: 5 of 100, the cow's movement 0.25, 0.9 x 1.3 at 0.5, no experience_reward and no
        // loot, ageable 1200 s.
        Assert.Equal(new BabyForm(0.05f, 0.35f, (0.49f, 0.98f), 0.5f, 12, -1, true, -1), MobDefinitions.Zombie.Baby);
        Assert.Equal(new BabyForm(0.05f, 0.25f, (0.45f, 0.65f), 0.5f, 0, -1, false, 24000), MobDefinitions.Cow.Baby);
        Assert.Null(MobDefinitions.Skeleton.Baby);
    }

    [Fact]
    public void A_baby_zombie_runs_at_its_own_speed_and_is_shown_as_a_baby()
    {
        var fx = new IntentTestFixture();
        var player = fx.AddInGamePlayer("baby-watcher");
        player.PositionX = 0.5f;
        player.PositionZ = 0.5f;
        var client = new RecordingClientChannel();
        player.AttachClient(client);
        player.Chunks.Radius = 1;
        player.Chunks.RememberMany([(0, 0)]);
        var system = new ZombieSystem(fx.World, fx.Players, new EntityRuntime(), fx.Context.ItemPalette, ScriptedRandom.Scans());
        var id = system.Spawn(10.5f, Y, 0.5f, baby: true);

        system.Tick(fx.Clock, fx.Players.Online);

        Assert.True(system.Stores.Positions.TryGet(id, out var pos));
        Assert.Equal(10.5f - 0.35f * GroundMobMovement.WalkStepPerSpeed, pos.X, 4);
        var form = Assert.IsType<MobForm>(Assert.Single(client.Of("SendAddMob"))[^1]);
        Assert.Equal(new MobForm(true, 0.5f, 0.49f, 0.98f), form);
    }

    [Fact]
    public void A_baby_zombies_reach_is_its_own_box()
    {
        var fx = new IntentTestFixture();
        var player = fx.AddInGamePlayer("reach");
        var stores = new EntityRuntime();
        var core = new MobCore(MobDefinitions.Zombie, fx.World, fx.Players, stores, fx.Context.ItemPalette);
        var adult = core.Spawn(player.PositionX + 1.37f, player.PositionY, player.PositionZ);
        var baby = core.Spawn(player.PositionX + 1.37f, player.PositionY, player.PositionZ, baby: true);

        // The adult's box (0.6) grown by 0.8 reaches 1.4 between centres; the baby's (0.49) reaches 1.345.
        Assert.True(core.InMeleeReach(stores.Positions.GetRef(adult), player, adult));
        Assert.False(core.InMeleeReach(stores.Positions.GetRef(baby), player, baby));
        Assert.Equal(0.98f * MobCore.EyeHeightFraction, core.EyeHeightOf(baby), 4);
    }

    [Fact]
    public void A_baby_zombies_death_gives_its_own_experience()
    {
        var fx = new IntentTestFixture();
        var player = fx.AddInGamePlayer("slayer");
        var system = new ZombieSystem(fx.World, fx.Players, new EntityRuntime(), fx.Context.ItemPalette);
        var id = system.Spawn(player.PositionX + 1, player.PositionY, player.PositionZ, baby: true);

        Assert.True(system.TryApplyDamage(id, DamageSource.MeleeFrom(player.RuntimeId), 100f, fx.Players.Online, fx.Clock.CurrentTick));

        Assert.False(system.Stores.Entities.IsAlive(id));
        Assert.Equal(12, fx.World.ExperienceOrbs.Active.Sum(orb => orb.Value));
    }

    [Fact]
    public void A_calf_drops_nothing_and_grows_up_into_a_cow()
    {
        var fx = new IntentTestFixture();
        var player = fx.AddInGamePlayer("farmer");
        player.PositionX = 8f;
        var client = new RecordingClientChannel();
        player.AttachClient(client);
        player.Chunks.Radius = 1;
        player.Chunks.RememberMany([(0, 0)]);
        var stores = new EntityRuntime();
        var system = new CowSystem(fx.World, fx.Players, stores, fx.Context.ItemPalette, new Random(1));
        var calf = system.Spawn(0.5f, Y, 0.5f, baby: true);
        Assert.Equal(24000, stores.Babies.GetRef(calf).GrowTicksLeft);

        stores.Babies.GetRef(calf).GrowTicksLeft = 3; // the pack's 24000 ticks, shortened
        for (var tick = 0; tick < 3; tick++)
        {
            fx.Clock.Advance();
            system.Tick(fx.Clock, fx.Players.Online);
        }

        Assert.False(stores.Babies.Has(calf));
        var grown = Assert.IsType<MobForm>(Assert.Single(client.Of("SendMobForm"))[1]);
        Assert.False(grown.Baby);
        Assert.Equal((0.9f, 1.3f), (grown.Width, grown.Height));

        var second = system.Spawn(2.5f, Y, 0.5f, baby: true);
        Assert.True(system.TryApplyDamage(second, DamageSource.MeleeFrom(player.RuntimeId), 100f, fx.Players.Online, fx.Clock.CurrentTick));
        Assert.Empty(fx.World.FloorDrops.Snapshot()); // a calf's form has no loot
    }

    [Fact]
    public void A_cow_born_of_breeding_is_a_calf()
    {
        var fx = new IntentTestFixture();
        var player = fx.AddInGamePlayer("farmer");
        player.PositionX = 0;
        player.PositionZ = 0;
        var stores = new EntityRuntime();
        var system = new CowSystem(fx.World, fx.Players, stores, fx.Context.ItemPalette, new Random(1));
        system.SpawnCow(0, Y, 0);
        system.SpawnCow(1, Y, 0);

        system.Tick(fx.Clock, fx.Players.Online);

        Assert.Equal(1, system.BirthCount);
        Assert.Single(system.Cows, stores.Babies.Has);
    }

    [Fact]
    public void Spawning_makes_a_baby_at_the_packs_chance()
    {
        var fx = new IntentTestFixture();
        var stores = new EntityRuntime();
        var zombies = new ZombieSystem(fx.World, fx.Players, stores, fx.Context.ItemPalette);
        var registry = SpeciesRegistry.Of(zombies);
        var babies = 0;
        const int draws = 20000;
        for (var i = 0; i < draws; i++)
            if (registry.RollsBaby(zombies)) babies++;

        Assert.InRange(babies / (double)draws, 0.04, 0.06); // 5% (zombie) by the pack's weights
        var projectiles = new ProjectileSystem(fx.World, fx.Players, stores, new DamageDispatch(), new PlayerSpatialIndex());
        Assert.False(SpeciesRegistry.Of(new SkeletonSystem(fx.World, fx.Players, stores, projectiles, fx.Context.ItemPalette))
            .RollsBaby(new SkeletonSystem(fx.World, fx.Players, stores, projectiles, fx.Context.ItemPalette)));
    }
}
