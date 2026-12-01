using System.Text.Json;
using Xunit;
using Zenith.Ecs;
using Zenith.Gameplay.Entities;
using Zenith.Gameplay.Filters;
using Zenith.Gameplay.Policy;
using Zenith.Gameplay.Ports;
using Zenith.Gameplay.Survival;
using Zenith.Player;
using Zenith.World;

namespace Zenith.Tests;

public sealed class LightningAndProjectileTests
{
    private sealed class DenyCausePolicy(EnvironmentCause denied) : IEnvironmentChangePolicy
    {
        public PolicyDecision Evaluate(in EnvironmentChangeProposal proposal) =>
            proposal.Cause == denied ? PolicyDecision.Deny("blocked") : PolicyDecision.Allow;
    }

    [Fact]
    public void IsFamily_filter_matches_self_and_other_subject_family_lists()
    {
        var parser = new FilterParser(FilterRegistry.CreateDefault());
        using var selfDoc = JsonDocument.Parse("""{ "test": "is_family", "subject": "self", "value": "undead" }""");
        using var otherDoc = JsonDocument.Parse("""{ "test": "is_family", "subject": "other", "value": "lightning" }""");
        var selfFilter = parser.Parse(selfDoc.RootElement, "self");
        var otherFilter = parser.Parse(otherDoc.RootElement, "other");

        var fx = new IntentTestFixture();
        var hit = new FilterContext(fx.World, 0, 64, 0, 0, new HashSet<string> { "zombie", "undead" }, new HashSet<string> { "lightning" });
        var miss = new FilterContext(fx.World, 0, 64, 0, 0, new HashSet<string> { "creeper", "monster" }, new HashSet<string> { "player" });

        Assert.True(selfFilter.Matches(hit));
        Assert.True(otherFilter.Matches(hit));
        Assert.False(selfFilter.Matches(miss));
        Assert.False(otherFilter.Matches(miss));
    }

    [Fact]
    public void Lightning_strike_charges_creeper_and_burns_skeleton_zombie_and_player()
    {
        var fx = new IntentTestFixture();
        var observer = fx.AddInGamePlayer("victim");
        observer.PositionX = 0.5f;
        observer.PositionY = 65f;
        observer.PositionZ = 0.5f;
        observer.Chunks.Radius = -1;
        var client = new RecordingClientChannel();
        observer.AttachClient(client);

        fx.World.SetBlock(0, 64, 0, Blocks.Stone);
        fx.World.SetBlock(1, 64, 0, Blocks.Stone);

        var stores = new EntityRuntime();
        var damage = new DamageDispatch();
        var creepers = new CreeperSystem(fx.World, fx.Players, stores, fx.Context.ItemPalette, fx.Context.EnvironmentPolicies, new Random(1));
        var projectiles = new ProjectileSystem(fx.World, fx.Players, stores, damage, new PlayerSpatialIndex(), new Random(1));
        var skeletons = new SkeletonSystem(fx.World, fx.Players, stores, projectiles, fx.Context.ItemPalette, new Random(1));
        var zombies = new ZombieSystem(fx.World, fx.Players, stores, fx.Context.ItemPalette);
        damage.Register(creepers);
        damage.Register(skeletons.Owns, skeletons.TryApplyDamage);
        damage.Register(zombies);

        var creeperId = creepers.SpawnCreeper(1.5f, 65f, 0.5f);
        var skeletonId = skeletons.SpawnSkeleton(2.0f, 65f, 0.5f);
        var zombieId = zombies.SpawnZombie(-1.5f, 65f, 0.5f);
        creepers.Tick(fx.Clock, fx.Players.Online); // establish viewer set so Powered broadcasts

        var bodies = new LivingBodies(fx.Players, stores, damage);
        var hazards = new HazardSystem(bodies, fx.World, fx.Context.ItemPalette, _ => false);
        var transients = new TransientActorSystem(fx.Players, stores);
        var lightning = new LightningSystem(fx.World, fx.Players, stores, damage, bodies, transients, fx.Context.EnvironmentPolicies, new Random(2));

        client.Calls.Clear();
        var bolt = lightning.StrikeAt(0, 65, 0, fx.Players.Online, fx.Clock.CurrentTick);

        // Bolt transient actor spawned and thunder + explosion sounds played.
        Assert.Contains(bolt, transients.Actors);
        Assert.Contains(client.Calls, c => c.Call == "SendAddTransientActor" && Equals(c.Args[0], TransientActorKind.LightningBolt));
        Assert.Contains(client.Calls, c => c.Call == "SendSoundCue" && Equals(c.Args[0], SoundCue.Thunder));

        // Creeper took zero health damage, became charged, and broadcast Powered.
        Assert.True(stores.Health.TryGet(creeperId, out var creeperHealth));
        Assert.Equal(20f, creeperHealth.State.Current);
        Assert.True(creepers.CreeperStates.TryGet(creeperId, out var creeperState));
        Assert.True(creeperState.IsCharged);
        Assert.Equal(0, hazards.BurnTicksOf(creeperId));
        Assert.Contains(client.Calls, c => c.Call == "SendActorPowered" && Equals(c.Args[1], true));

        // A skeleton is not lightning-immune: the pack gives that sensor only to the skeleton-trap horsemen (ADR §187).
        Assert.True(stores.Health.TryGet(skeletonId, out var skeletonHealth));
        Assert.Equal(15f, skeletonHealth.State.Current);
        Assert.Equal(LightningSystem.EntityIgniteTicks, hazards.BurnTicksOf(skeletonId));

        // Zombie and player both took lightning damage and caught fire for 160 ticks.
        Assert.True(stores.Health.TryGet(zombieId, out var zombieHealth));
        Assert.Equal(15f, zombieHealth.State.Current);
        Assert.Equal(LightningSystem.EntityIgniteTicks, hazards.BurnTicksOf(zombieId));
        Assert.Equal(15f, observer.Health);
        Assert.Equal(LightningSystem.EntityIgniteTicks, observer.BurnTicks);

        // Fire placed at the strike cell on Normal difficulty.
        Assert.True(Blocks.IsFire(fx.World.GetBlock(0, 65, 0)));

        // Bolt despawns cleanly after its 20-tick lifetime.
        for (var i = 0; i < 20; i++)
        {
            fx.Clock.AdvanceBy(1);
            transients.Tick(fx.Clock, fx.Players.Online);
        }
        Assert.Empty(transients.Actors);
    }

    [Fact]
    public void Charged_creeper_detonates_with_power_six_carving_deeper_than_normal_creeper()
    {
        static int CarveWithCreeper(bool charged)
        {
            var fx = new IntentTestFixture();
            for (var x = -8; x <= 8; x++)
                for (var y = 56; y <= 64; y++)
                    for (var z = -8; z <= 8; z++)
                        fx.World.SetBlock(x, y, z, Blocks.Dirt);

            var bait = fx.AddInGamePlayer("bait");
            bait.PositionX = 1.5f;
            bait.PositionY = 65f;
            bait.PositionZ = 0.5f;

            var stores = new EntityRuntime();
            var damage = new DamageDispatch();
            // ADR §228: a mob without a target scans with a 1 in 10 chance; every scan happens here, so it finds its target on the first tick.
            var creepers = new CreeperSystem(fx.World, fx.Players, stores, fx.Context.ItemPalette, fx.Context.EnvironmentPolicies, ScriptedRandom.Scans(7));
            damage.Register(creepers);
            var id = creepers.SpawnCreeper(0.5f, 65f, 0.5f);

            if (charged)
                damage.TryApplyDamage(id, DamageSource.Lightning, 5f, fx.Players.Online, fx.Clock.CurrentTick);

            for (var i = 0; i < 35 && creepers.ExplosionCount == 0; i++)
            {
                fx.Clock.AdvanceBy(1);
                creepers.Tick(fx.Clock, fx.Players.Online);
            }

            Assert.Equal(1, creepers.ExplosionCount);
            return creepers.Explosion.Destroyed.Count;
        }

        var normalDestroyed = CarveWithCreeper(charged: false);
        var chargedDestroyed = CarveWithCreeper(charged: true);
        Assert.True(chargedDestroyed > normalDestroyed * 2, $"Expected charged blast ({chargedDestroyed}) to carve well over 2x normal ({normalDestroyed}).");
    }

    [Fact]
    public void Lightning_respects_environment_fire_policy_veto()
    {
        var fx = new IntentTestFixture();
        fx.Context.EnvironmentPolicies.Register(new DenyCausePolicy(EnvironmentCause.Fire));
        fx.World.SetBlock(4, 64, 4, Blocks.Stone);

        var stores = new EntityRuntime();
        var damage = new DamageDispatch();
        var bodies = new LivingBodies(fx.Players, stores, damage);
        var hazards = new HazardSystem(bodies, fx.World, fx.Context.ItemPalette, _ => false);
        var transients = new TransientActorSystem(fx.Players, stores);
        var lightning = new LightningSystem(fx.World, fx.Players, stores, damage, bodies, transients, fx.Context.EnvironmentPolicies, new Random(3));

        lightning.StrikeAt(4, 65, 4, fx.Players.Online, fx.Clock.CurrentTick);

        Assert.Equal(Blocks.Air, fx.World.GetBlock(4, 65, 4));
    }

    [Fact]
    public void Splash_potion_scales_effect_duration_by_distance_and_water_splash_douses_fire()
    {
        var fx = new IntentTestFixture();
        fx.World.SetBlock(0, 63, 0, Blocks.Stone);
        fx.World.SetBlock(0, 64, 0, Blocks.Fire);

        var near = fx.AddInGamePlayer("near");
        near.PositionX = 0.5f;
        near.PositionY = 64f;
        near.PositionZ = 0.5f;
        near.Chunks.Radius = -1;
        var nearClient = new RecordingClientChannel();
        near.AttachClient(nearClient);
        HazardSystem.Ignite(Living.OfPlayer(near, fx.Players), 100, fx.Players.Online);

        var mid = fx.AddInGamePlayer("mid");
        mid.PositionX = 2.5f; // ~2 blocks away -> ~50% potency
        mid.PositionY = 64f;
        mid.PositionZ = 0.5f;

        var far = fx.AddInGamePlayer("far");
        far.PositionX = 6.5f; // > 4 blocks -> untouched
        far.PositionY = 64f;
        far.PositionZ = 0.5f;

        var stores = new EntityRuntime();
        var damage = new DamageDispatch();
        var spatial = new PlayerSpatialIndex();
        var mobEffects = new LivingBodies(fx.Players, stores, damage);
        var mobHazards = new HazardSystem(new LivingBodies(fx.Players, stores, damage), fx.World, fx.Context.ItemPalette, _ => false);
        var projectiles = new ProjectileSystem(fx.World, fx.Players, stores, damage, spatial);

        EffectSpec[] speed = [new EffectSpec(EffectType.Speed, Amplifier: 0, DurationTicks: 3600)];
        var splashSpeed = ProjectileConfig.SplashPotion(hit =>
            PotionSplash.ApplyEffects(hit, speed, fx.Players, stores, mobEffects));

        projectiles.TrySpawn(splashSpeed, near.RuntimeId, 0.5f, 64.2f, 0.5f, 0f, -0.5f, 0f, fx.Players.Online);
        spatial.Rebuild(fx.Players.Online);
        projectiles.Tick(fx.Clock, fx.Players.Online);

        Assert.Contains(nearClient.Calls, c => c.Call == "SendSoundCue" && Equals(c.Args[0], SoundCue.GlassBreak));
        Assert.True(near.Effects.Active.TryGetValue(EffectType.Speed, out var nearSpeed));
        Assert.True(mid.Effects.Active.TryGetValue(EffectType.Speed, out var midSpeed));
        Assert.False(far.Effects.Active.ContainsKey(EffectType.Speed));
        Assert.True(nearSpeed.ExpiresAtTick > midSpeed.ExpiresAtTick);

        // Now throw a splash water bottle onto the burning cell and burning player.
        var splashWater = ProjectileConfig.SplashPotion(hit =>
            PotionSplash.DouseFire(hit, fx.World, fx.Context.EnvironmentPolicies, new LivingBodies(fx.Players, stores, damage)));
        projectiles.TrySpawn(splashWater, near.RuntimeId, 0.5f, 64.2f, 0.5f, 0f, -0.5f, 0f, fx.Players.Online);
        projectiles.Tick(fx.Clock, fx.Players.Online);

        Assert.Equal(Blocks.Air, fx.World.GetBlock(0, 64, 0));
        Assert.Equal(0, near.BurnTicks);
    }

    [Fact]
    public void Lingering_cloud_pulses_quarter_duration_shrinks_on_use_and_respects_reapplication_delay()
    {
        var fx = new IntentTestFixture();
        var player = fx.AddInGamePlayer("cloud-walker");
        player.PositionX = 0f;
        player.PositionY = 64f;
        player.PositionZ = 0f;
        player.Chunks.Radius = -1;

        var stores = new EntityRuntime();
        var damage = new DamageDispatch();
        var mobEffects = new LivingBodies(fx.Players, stores, damage);
        var transients = new TransientActorSystem(fx.Players, stores, mobEffects);

        var cloud = transients.SpawnAreaEffectCloud(
            0f, 64f, 0f,
            [new EffectSpec(EffectType.Regeneration, Amplifier: 0, DurationTicks: 800)],
            fx.Players.Online,
            initialRadius: 1.4f);

        // During the first 9 ticks (grace window), nothing is applied.
        for (var i = 0; i < 9; i++)
        {
            fx.Clock.AdvanceBy(1);
            transients.Tick(fx.Clock, fx.Players.Online);
        }
        Assert.False(player.Effects.Active.ContainsKey(EffectType.Regeneration));

        // Tick 10: first pulse applies 800 / 4 = 200 ticks and shrinks radius by ~0.505 -> ~0.895.
        fx.Clock.AdvanceBy(1);
        transients.Tick(fx.Clock, fx.Players.Online);
        Assert.True(player.Effects.Active.TryGetValue(EffectType.Regeneration, out var firstGrant));
        Assert.Equal(fx.Clock.CurrentTick + 200UL, firstGrant.ExpiresAtTick);
        Assert.InRange(transients.RadiusOf(cloud), 0.85f, 0.92f);

        // Tick 20: player is still on the 40-tick reapplication cooldown -> radius only shrank by tick growth, not use growth.
        for (var i = 0; i < 10; i++)
        {
            fx.Clock.AdvanceBy(1);
            transients.Tick(fx.Clock, fx.Players.Online);
        }
        Assert.InRange(transients.RadiusOf(cloud), 0.80f, 0.88f);

        // Advance past age 50 (cooldown expires at age 10 + 40 = 50): next pulse shrinks radius below 0.5 and despawns the cloud.
        for (var i = 0; i < 30; i++)
        {
            fx.Clock.AdvanceBy(1);
            transients.Tick(fx.Clock, fx.Players.Online);
        }
        Assert.Empty(transients.Actors);
    }
}
