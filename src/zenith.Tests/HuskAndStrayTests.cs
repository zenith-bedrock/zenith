using Xunit;
using Zenith.Ecs;
using Zenith.Gameplay.Entities;
using Zenith.Gameplay.Survival;
using Zenith.World;

namespace Zenith.Tests;

/// <summary>
/// ADR §234: the husk and the stray are species of their own on the registry, each a row of pack data and one registration line; their
/// systems are the zombie's and the skeleton's. A melee hit leaves the pack's attack effect, and the sun burns a species by its pack's
/// <c>minecraft:burns_in_daylight</c>.
/// </summary>
public sealed class HuskAndStrayTests
{
    private const int Y = Blocks.FlatSpawnY;

    [Fact]
    public void The_husk_and_the_stray_are_the_packs()
    {
        var husk = MobDefinitions.Husk;
        // minecraft:attack damage 3 with effect_name hunger, effect_duration 30 s; melee_box_attack; zombie_husk_adult movement 0.23.
        Assert.Equal(new MeleeProfile(3f, 0.8f, 20, 90f, 0f, new AttackEffect(EffectType.Hunger, 600, 0)), husk.Melee);
        Assert.Equal(new MovementProfile(0.23f, 1f, 16f), husk.Movement);
        Assert.Equal(new TargetingProfile(25f, 35f, true, 60, true, 10), husk.Targeting);
        Assert.Equal(0.35f, husk.Baby!.Speed);
        Assert.Equal("zombie", husk.LootTable); // its loot is the zombie's table
        // No minecraft:burns_in_daylight on the husk; the zombie, skeleton and stray have it.
        Assert.False(husk.BurnsInDaylight);
        Assert.True(MobDefinitions.Zombie.BurnsInDaylight && MobDefinitions.Skeleton.BurnsInDaylight && MobDefinitions.Stray.BurnsInDaylight);

        var stray = MobDefinitions.Stray;
        Assert.Equal(new RangedAttackProfile(60, 60, 40, 40, 15f), stray.Ranged);
        Assert.Equal(new MovementProfile(0.25f, 1f, 16f), stray.Movement);
        Assert.True(stray.Navigation!.AvoidSun && stray.Navigation.AvoidWater);
        Assert.Null(MobDefinitions.Zombie.Melee!.Effect);
    }

    [Fact]
    public void A_husk_hit_leaves_hunger()
    {
        var fx = new IntentTestFixture();
        var player = fx.AddInGamePlayer("hungry");
        var system = new HuskSystem(fx.World, fx.Players, new EntityRuntime(), fx.Context.ItemPalette, ScriptedRandom.Scans());
        system.Spawn(player.PositionX + 1f, player.PositionY, player.PositionZ);

        for (var tick = 0; tick < 20 && player.Health >= 20f; tick++)
        {
            fx.Clock.Advance();
            system.Tick(fx.Clock, fx.Players.Online);
        }

        Assert.True(player.Health < 20f);
        Assert.True(player.Effects.Active.TryGetValue(EffectType.Hunger, out var hunger));
        Assert.Equal(0, hunger.Amplifier);
    }

    [Fact]
    public async Task The_sun_burns_a_zombie_and_spares_a_husk()
    {
        var fx = new IntentTestFixture();
        await fx.World.GetOrCreateColumnAsync(0, 0);
        for (var x = 0; x < 16; x++)
            for (var z = 0; z < 16; z++)
            {
                fx.World.SetBlock(x, 199, z, Blocks.Stone);
                for (var y = 200; y < 212; y++) fx.World.SetBlock(x, y, z, Blocks.Air);
            }

        var stores = new EntityRuntime();
        var zombies = new ZombieSystem(fx.World, fx.Players, stores, fx.Context.ItemPalette);
        var husks = new HuskSystem(fx.World, fx.Players, stores, fx.Context.ItemPalette);
        var damage = new DamageDispatch();
        damage.Register(zombies);
        damage.Register(husks);
        var zombie = zombies.SpawnZombie(4.5f, 200f, 8.5f);
        var husk = husks.Spawn(11.5f, 200f, 8.5f);
        var hazard = new HazardSystem(new LivingBodies(fx.Players, stores, damage), fx.World, fx.Context.ItemPalette, SpeciesRegistry.Of(zombies, husks));
        fx.Clock.AdvanceBy(2000);

        for (var i = 0; i < 20; i++)
        {
            fx.Clock.AdvanceBy(1);
            hazard.Tick(fx.Clock, fx.Players.Online);
        }

        Assert.True(hazard.BurnTicksOf(zombie) > 0);
        Assert.Equal(0, hazard.BurnTicksOf(husk));
    }

    [Fact]
    public void A_stray_shoots_like_a_skeleton()
    {
        // The skeleton's own long-range test, with a stray: the same pack ranged attack lands a hit 10 blocks away.
        var fx = new IntentTestFixture();
        var target = fx.AddInGamePlayer("archery");
        target.PositionY = Y;
        var stores = new EntityRuntime();
        var spatial = new PlayerSpatialIndex();
        var projectiles = new ProjectileSystem(fx.World, fx.Players, stores, new DamageDispatch(), spatial);
        var strays = new StraySystem(fx.World, fx.Players, stores, projectiles, fx.Context.ItemPalette, ScriptedRandom.Scans(7));
        strays.Spawn(target.PositionX + 10f, Y, target.PositionZ);
        var health = target.Health;

        for (var i = 0; i < 60; i++)
        {
            fx.Clock.Advance();
            strays.Tick(fx.Clock, fx.Players.Online);
            spatial.Rebuild(fx.Players.Online);
            projectiles.Tick(fx.Clock, fx.Players.Online);
        }

        Assert.True(target.Health < health, "the stray's arrow hit");
    }
}
