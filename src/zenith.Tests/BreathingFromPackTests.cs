using Xunit;
using Zenith.Ecs;
using Zenith.Gameplay.Entities;
using Zenith.Gameplay.Survival;
using Zenith.World;

namespace Zenith.Tests;

/// <summary>
/// ADR §220: what a mob breathes is its pack <c>minecraft:breathable</c>. Zombies and skeletons breathe water and never drown, the iron
/// golem has no component and does not breathe, fish breathe only water; breath refills five a tick.
/// </summary>
public sealed class BreathingFromPackTests
{
    private const int Level = 200;

    public BreathingFromPackTests() => Blocks.EnsureLoaded();

    [Fact]
    public void The_species_breath_is_the_packs()
    {
        Assert.True(MobDefinitions.Zombie.Breath is { BreathesAir: true, BreathesWater: true });
        Assert.True(MobDefinitions.Skeleton.Breath is { BreathesWater: true });
        Assert.True(MobDefinitions.Cow.Breath is { BreathesAir: true, BreathesWater: false, TotalSupplySeconds: 15 });
        Assert.True(MobDefinitions.Fish.Breath is { BreathesAir: false, BreathesWater: true });
        Assert.Null(MobDefinitions.Golem.Breath);
    }

    [Fact]
    public void Breath_refills_five_a_tick_and_runs_down_one()
    {
        Assert.Equal(105, Breathing.Breathe(100, breathing: true, maxAir: 300, out _));
        Assert.Equal(300, Breathing.Breathe(298, breathing: true, maxAir: 300, out _));
        Assert.Equal(99, Breathing.Breathe(100, breathing: false, maxAir: 300, out var drowning));
        Assert.False(drowning);
    }

    [Fact]
    public async Task A_zombie_under_water_keeps_its_breath_and_a_cow_loses_it()
    {
        var fx = new IntentTestFixture();
        await fx.World.GetOrCreateColumnAsync(0, 0);
        for (var x = 0; x < 16; x++)
            for (var z = 0; z < 16; z++)
            {
                fx.World.SetBlock(x, Level - 1, z, Blocks.Stone);
                for (var y = Level; y < Level + 4; y++) fx.World.SetBlock(x, y, z, Blocks.Water);
            }

        var stores = new EntityRuntime();
        var zombies = new ZombieSystem(fx.World, fx.Players, stores, fx.Context.ItemPalette);
        var cows = new CowSystem(fx.World, fx.Players, stores, fx.Context.ItemPalette, new Random(1));
        var damage = new DamageDispatch();
        damage.Register(zombies.Owns, zombies.TryApplyDamage);
        damage.Register(cows.Owns, cows.TryApplyDamage);
        var zombie = zombies.SpawnZombie(4.5f, Level, 4.5f);
        var cow = cows.SpawnCow(10.5f, Level, 10.5f);
        var bodies = new LivingBodies(fx.Players, stores, damage);
        var hazard = new HazardSystem(bodies, fx.World, fx.Context.ItemPalette, _ => false,
            breathOf: id => zombies.Owns(id) ? MobDefinitions.Zombie.Breath : cows.Owns(id) ? MobDefinitions.Cow.Breath : null);

        for (var i = 0; i < 40; i++)
        {
            fx.Clock.Advance();
            hazard.Tick(fx.Clock, fx.Players.Online);
        }

        Assert.Equal(Breathing.MaxAirSupply, bodies.Mob(zombie).AirSupply);
        Assert.True(bodies.Mob(cow).AirSupply < Breathing.MaxAirSupply);
    }
}
