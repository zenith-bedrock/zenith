using Xunit;
using Zenith.Ecs;
using Zenith.Gameplay.Entities;
using Zenith.Gameplay.Survival;
using Zenith.World;

namespace Zenith.Tests;

/// <summary>ADR §191: a hit on a mob runs the body stages players and mobs share, and returns what each stage did; an effect is one code for both.</summary>
public sealed class DamagePipelineTests
{
    private static (IntentTestFixture Fx, EntityRuntime Stores, DamageDispatch Damage, EntityId Zombie) Stage()
    {
        var fx = new IntentTestFixture();
        for (var x = 0; x < 16; x++)
            for (var z = 0; z < 16; z++)
                fx.World.SetBlock(x, 199, z, Blocks.Stone);
        var stores = new EntityRuntime();
        var zombies = new ZombieSystem(fx.World, fx.Players, stores, fx.Context.ItemPalette);
        var damage = new DamageDispatch(stores);
        damage.Register(zombies);
        return (fx, stores, damage, zombies.SpawnZombie(8.5f, 200f, 8.5f));
    }

    [Fact]
    public void A_mob_immune_to_fire_refuses_a_fire_hit_at_the_fire_immunity_stage()
    {
        var (fx, stores, damage, zombie) = Stage();
        Assert.True(stores.TryGetBody(zombie, out var body));
        Assert.True(body.Give(EffectType.FireResistance, 0, 1000, 0));

        var result = damage.Apply(zombie, DamageSource.Fire, 4f, fx.Players.Online, 1);

        Assert.False(result.Applied);
        Assert.Equal(new DamageStep(DamageStage.FireImmunity, 4f, 0f), result.Breakdown.Of(DamageStage.FireImmunity));
        Assert.Equal(body.Health.Maximum, body.Health.Current);
    }

    [Fact]
    public void Resistance_shrinks_a_hit_on_a_mob_and_the_breakdown_says_by_how_much()
    {
        var (fx, stores, damage, zombie) = Stage();
        Assert.True(stores.TryGetBody(zombie, out var body));
        Assert.True(body.Give(EffectType.Resistance, 1, 1000, 0));   // level 2: 40% less
        var before = body.Health.Current;

        var result = damage.Apply(zombie, DamageSource.Generic, 5f, fx.Players.Online, 1);

        Assert.True(result.Applied);
        var step = Assert.IsType<DamageStep>(result.Breakdown.Of(DamageStage.Resistance));
        Assert.Equal(5f, step.Before);
        Assert.Equal(3f, step.After, 3);
        Assert.Equal(before - 3f, body.Health.Current, 3);
    }

    [Fact]
    public void A_mob_nobody_owns_takes_nothing()
    {
        var (fx, stores, damage, _) = Stage();
        var stray = stores.Entities.Create();
        Assert.False(damage.Apply(stray, DamageSource.Generic, 5f, fx.Players.Online, 1).Applied);
    }

    [Fact]
    public void One_effect_given_through_the_living_handle_acts_alike_on_a_player_and_a_mob()
    {
        var (fx, stores, damage, zombie) = Stage();
        var player = fx.AddInGamePlayer("alike");
        var bodies = new LivingBodies(fx.Players, stores, damage);
        var effects = new EffectSystem(bodies, fx.Context.Gate);
        Assert.True(stores.TryGetBody(zombie, out var mobBody));

        foreach (var living in new[] { bodies.Player(player), bodies.Mob(zombie) })
        {
            Assert.True(EffectSystem.Give(living, EffectType.HealthBoost, 0, 40, fx.Clock.CurrentTick, fx.Players.Online));
            Assert.False(EffectSystem.Give(living, EffectType.HealthBoost, 0, 10, fx.Clock.CurrentTick, fx.Players.Online)); // weaker: ignored
        }
        Assert.Equal(player.Body.Health.BaseMaximum + 4f, player.Body.Health.Maximum);
        Assert.Equal(mobBody.Health.BaseMaximum + 4f, mobBody.Health.Maximum);

        for (var i = 0; i < 41; i++)
        {
            fx.Clock.Advance();
            effects.Tick(fx.Clock, fx.Players.Online);
        }
        Assert.Empty(player.Body.Effects.Active);   // both expire on the same tick rule
        Assert.Empty(mobBody.Effects.Active);
        Assert.Equal(player.Body.Health.BaseMaximum, player.Body.Health.Maximum);
        Assert.Equal(mobBody.Health.BaseMaximum, mobBody.Health.Maximum);
    }

    [Fact]
    public void A_mobs_hazard_counters_live_on_the_mob_and_only_while_off_rest()
    {
        var (fx, stores, damage, zombie) = Stage();
        var bodies = new LivingBodies(fx.Players, stores, damage);
        var mob = bodies.Mob(zombie);
        Assert.False(stores.Hazards.Has(zombie));
        Assert.Equal(Breathing.MaxAirSupply, mob.AirSupply);

        HazardSystem.Ignite(mob, 40, fx.Players.Online);
        Assert.True(stores.Hazards.TryGet(zombie, out var state));
        Assert.Equal(40, state.BurnTicks);
        Assert.Equal(40, new HazardSystem(bodies, fx.World, fx.Context.ItemPalette).BurnTicksOf(zombie));

        HazardSystem.Extinguish(mob, fx.Players.Online);
        Assert.False(stores.Hazards.Has(zombie));   // back at rest: no component, nothing kept on the side
    }
}
