using Zenith.Ecs;
using Zenith.Gameplay.Entities;
using Xunit;

namespace Zenith.Tests;

/// <summary>
/// Every species with a <c>melee</c> block in <c>mobs.json</c> hits, cools down and swings through the one
/// <see cref="MobCore.TryMeleeAttack"/>: the numbers are data, the behaviour is shared.
/// </summary>
public sealed class MeleeAttackTests
{
    private static (IntentTestFixture Fx, Player.Player Target, RecordingClientChannel Client) Arena()
    {
        var fx = new IntentTestFixture();
        var target = fx.AddInGamePlayer("victim");
        var client = new RecordingClientChannel();
        target.AttachClient(client);
        target.Chunks.Radius = 1;
        target.Chunks.RememberMany([(0, 0)]);
        return (fx, target, client);
    }

    [Fact]
    public void Only_species_with_a_melee_profile_have_a_melee_cooldown_component()
    {
        var stores = new EntityRuntime();
        var fx = new IntentTestFixture();
        var zombies = new ZombieSystem(fx.World, fx.Players, stores, fx.Context.ItemPalette);
        var cows = new CowSystem(fx.World, fx.Players, stores, fx.Context.ItemPalette);

        Assert.True(stores.MeleeCooldowns.Has(zombies.SpawnZombie(0, -60, 0)));
        Assert.False(stores.MeleeCooldowns.Has(cows.SpawnCow(0, -60, 0)));
    }

    [Fact]
    public void A_zombie_hits_for_its_profile_damage_swings_and_then_waits_out_the_cooldown()
    {
        var (fx, target, client) = Arena();
        var melee = MobDefinitions.Zombie.Melee!;
        // ADR §228: a mob without a target scans with a 1 in 10 chance; every scan happens here, so it finds its target on the first tick.
        var zombies = new ZombieSystem(fx.World, fx.Players, new EntityRuntime(), fx.Context.ItemPalette, ScriptedRandom.Scans());
        zombies.SpawnZombie(target.PositionX + 1f, target.PositionY, target.PositionZ);
        var healthBefore = target.Health;

        // ADR §230: melee_box_attack's cooldown starts full and counts down while the goal runs, so the first hit lands on its 20th tick.
        for (var i = 0; i < melee.CooldownTicks - 1; i++)
        {
            zombies.Tick(fx.Clock, fx.Players.Online);
            fx.Clock.AdvanceBy(1);
        }
        Assert.Equal(healthBefore, target.Health);
        zombies.Tick(fx.Clock, fx.Players.Online);
        Assert.Equal(healthBefore - melee.Damage, target.Health);
        Assert.Equal(1, client.Count("SendAttackSwing"));

        for (var i = 0; i < melee.CooldownTicks - 1; i++)
        {
            fx.Clock.AdvanceBy(1);
            zombies.Tick(fx.Clock, fx.Players.Online);
        }
        Assert.Equal(healthBefore - melee.Damage, target.Health); // still cooling down

        fx.Clock.AdvanceBy(1);
        zombies.Tick(fx.Clock, fx.Players.Online);
        Assert.True(target.Health < healthBefore - melee.Damage); // cooldown over: second hit (the player's own hit-immunity may trim it)
        Assert.Equal(2, client.Count("SendAttackSwing"));
    }

    [Fact]
    public void A_target_beyond_the_profile_reach_is_not_hit()
    {
        var (fx, target, client) = Arena();
        var stores = new EntityRuntime();
        var zombies = new ZombieSystem(fx.World, fx.Players, stores, fx.Context.ItemPalette);
        var id = zombies.SpawnZombie(target.PositionX + 10f, target.PositionY, target.PositionZ);
        var core = new MobCore(MobDefinitions.Zombie, fx.World, fx.Players, stores, fx.Context.ItemPalette);

        Assert.False(core.TryMeleeAttack(id, target, fx.Clock.CurrentTick, fx.Players.Online));
        Assert.Equal(0, client.Count("SendAttackSwing"));
    }

    [Fact]
    public void An_aggravated_enderman_swings_when_it_hits_like_every_other_melee_species()
    {
        var (fx, target, client) = Arena();
        var endermen = new EndermanSystem(fx.World, fx.Players, new EntityRuntime(), fx.Context.ItemPalette, new Random(3));
        var id = endermen.SpawnEnderman(target.PositionX + 1f, target.PositionY, target.PositionZ);
        ref var state = ref endermen.EndermanStates.GetRef(id);
        state.AggroTargetRuntimeId = target.RuntimeId;
        state.AggroTicksRemaining = 100;
        var healthBefore = target.Health;

        // ADR §230: the cooldown starts full, so the first hit lands on the goal's 20th tick.
        for (var i = 0; i < MobDefinitions.Enderman.Melee!.CooldownTicks; i++)
        {
            fx.Clock.AdvanceBy(1);
            endermen.Tick(fx.Clock, fx.Players.Online);
        }

        Assert.Equal(healthBefore - MobDefinitions.Enderman.Melee!.Damage, target.Health);
        Assert.Equal(1, client.Count("SendAttackSwing"));
    }

    [Fact]
    public void Melee_profiles_are_the_packs_melee_box_attack()
    {
        // ADR §230: minecraft:attack's damage, and melee_box_attack's defaults (cooldown_time 1 s, horizontal_reach 0.8, melee_fov 90): the
        // spider's goal lives in minecraft:spider_angry, the enderman's in minecraft:enderman_angry, the golem's damage is a 7..21 range.
        Assert.Equal(new MeleeProfile(3f, 0.8f, 20, 90f), MobDefinitions.Zombie.Melee);
        Assert.Equal(new MeleeProfile(2f, 0.8f, 20, 90f), MobDefinitions.Spider.Melee);
        Assert.Equal(new MeleeProfile(7f, 0.8f, 20, 90f, 21f), MobDefinitions.Golem.Melee);
        Assert.Equal(new MeleeProfile(7f, 0.8f, 20, 90f), MobDefinitions.Enderman.Melee);
        Assert.Null(MobDefinitions.Cow.Melee);
        Assert.Null(MobDefinitions.Creeper.Melee); // its melee_attack never runs: the swell goal holds the move control in its reach
    }

    [Fact]
    public void Reach_is_the_attackers_box_grown_sideways_by_horizontal_reach()
    {
        var (fx, target, _) = Arena();
        var stores = new EntityRuntime();
        var core = new MobCore(MobDefinitions.Zombie, fx.World, fx.Players, stores, fx.Context.ItemPalette);
        var id = core.Spawn(target.PositionX, target.PositionY, target.PositionZ);
        ref var pos = ref stores.Positions.GetRef(id);

        // Half the zombie's 0.6, the reach 0.8 and half the player's 0.6: the boxes overlap below 1.4 apart, on either axis.
        pos.X = target.PositionX + 1.39f;
        Assert.True(core.InMeleeReach(pos, target));
        pos.X = target.PositionX + 1.41f;
        Assert.False(core.InMeleeReach(pos, target));
        pos.X = target.PositionX + 1.39f;
        pos.Z = target.PositionZ + 1.39f; // the reach is a box, so the corner counts
        Assert.True(core.InMeleeReach(pos, target));
        // Not grown upward: a player standing on the zombie's head (1.9 up) is out of reach.
        pos.X = target.PositionX;
        pos.Z = target.PositionZ;
        pos.Y = target.PositionY - 1.9f;
        Assert.False(core.InMeleeReach(pos, target));
    }

    [Fact]
    public void A_target_outside_the_field_of_view_is_not_hit_until_the_mob_turns()
    {
        var (fx, target, client) = Arena();
        var stores = new EntityRuntime();
        var core = new MobCore(MobDefinitions.Zombie, fx.World, fx.Players, stores, fx.Context.ItemPalette);
        var id = core.Spawn(target.PositionX + 1f, target.PositionY, target.PositionZ);
        stores.MeleeCooldowns.GetRef(id).TicksLeft = 0;
        stores.Positions.GetRef(id).Yaw = LookMath.YawTowards(1f, 0f); // looking straight away from the player

        var healthBefore = target.Health;
        Assert.False(core.TryMeleeAttack(id, target, fx.Clock.CurrentTick, fx.Players.Online));
        Assert.Equal(healthBefore, target.Health);

        stores.Positions.GetRef(id).Yaw = LookMath.YawTowards(-1f, 0f) + 80f; // within 90 degrees
        Assert.True(core.TryMeleeAttack(id, target, fx.Clock.CurrentTick, fx.Players.Online));
        Assert.True(target.Health < healthBefore);
    }
}
