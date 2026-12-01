using Xunit;
using Zenith.Ecs;
using Zenith.Gameplay.Entities;
using Zenith.World;

namespace Zenith.Tests;

/// <summary>
/// ADR §229: how a species walks is the pack's <c>minecraft:movement</c>, the <c>speed_multiplier</c> of the goal that moves it and
/// <c>minecraft:follow_range</c>, walked at the mean step of Falcon's move control on default-friction ground. A melee chaser follows a
/// target within its follow range until the two bodies touch; the skeleton's keep-distance is its ranged_attack's (see
/// <see cref="SkeletonSystemTests"/>).
/// </summary>
public sealed class MovementFromPackTests
{
    private const int Y = Blocks.FlatSpawnY;

    [Fact]
    public void The_profiles_are_the_packs()
    {
        // Zombie: minecraft:movement 0.23 (minecraft:zombie_adult), melee_box_attack with no speed_multiplier, no follow_range.
        Assert.Equal(new MovementProfile(0.23f, 1f, 16f), MobDefinitions.Zombie.Movement);
        // Spider: 0.3; its melee_box_attack lives in minecraft:spider_angry.
        Assert.Equal(new MovementProfile(0.3f, 1f, 16f), MobDefinitions.Spider.Movement);
        // Skeleton: 0.25, ranged_attack with no speed_multiplier.
        Assert.Equal(new MovementProfile(0.25f, 1f, 16f), MobDefinitions.Skeleton.Movement);
        // Creeper: 0.2, melee_attack speed_multiplier 1.25.
        Assert.Equal(new MovementProfile(0.2f, 1.25f, 16f), MobDefinitions.Creeper.Movement);
        // Iron golem: 0.25, melee_box_attack, follow_range 64.
        Assert.Equal(new MovementProfile(0.25f, 1f, 64f), MobDefinitions.Golem.Movement);
        // The passive species stroll: cow 0.25 × 0.8, villager 0.5 × 0.6 with follow_range 128.
        Assert.Equal(new MovementProfile(0.25f, 0.8f, 16f), MobDefinitions.Cow.Movement);
        Assert.Equal(new MovementProfile(0.5f, 0.6f, 128f), MobDefinitions.Villager.Movement);
        // The enderman teleports, the fish swims and the bat flies: none walks with this profile.
        Assert.Null(MobDefinitions.Enderman.Movement);
        Assert.Null(MobDefinitions.Fish.Movement);
        Assert.Null(MobDefinitions.Bat.Movement);

        // The skeleton's ranged_attack: attack_range 0..15, and the default target_in_sight_time of 1 s.
        Assert.Equal(0f, MobDefinitions.Skeleton.Ranged!.RangeMin);
        Assert.Equal(15f, MobDefinitions.Skeleton.Ranged!.Range);
        Assert.Equal(20, MobDefinitions.Skeleton.Ranged!.InSightTicks);
    }

    [Fact]
    public void A_walk_settles_at_the_mean_step_of_Falcons_move_control()
    {
        // m' = (m + 0.33 s) k while m² <= 0.4756 s², else m' = m k, with k = 0.6^0.5574929506502402 × 0.95: a four-tick cycle whose
        // mean is 0.6196 s.
        Assert.Equal(0.71457f, GroundMobMovement.GroundMotionKept, 4);
        Assert.Equal(0.6196f, GroundMobMovement.WalkStepPerSpeed, 4);
        Assert.Equal(0.23f * 0.6196f, MobDefinitions.Zombie.Movement!.StepPerTick, 4);
        Assert.Equal(0.25f * 0.6196f, MobDefinitions.Creeper.Movement!.StepPerTick, 4); // 0.2 × 1.25
    }

    [Fact]
    public void A_zombie_chases_at_the_ported_speed_from_its_data()
    {
        var fx = new IntentTestFixture();
        var player = Player(fx, 0.5f);
        var system = new ZombieSystem(fx.World, fx.Players, new EntityRuntime(), fx.Context.ItemPalette, ScriptedRandom.Scans());
        var id = system.SpawnZombie(10.5f, Y, 0.5f);

        system.Tick(fx.Clock, fx.Players.Online);

        Assert.True(system.Stores.Positions.TryGet(id, out var pos));
        // The adult zombie's minecraft:movement 0.23 walks 0.1425 blocks a tick.
        Assert.Equal(10.5f - MobDefinitions.Zombie.Movement!.StepPerTick, pos.X, 4);
        Assert.Equal(10.5 - 0.1425, pos.X, 0.0005);
        Assert.Equal(player.PositionZ, pos.Z, 4);
    }

    [Fact]
    public void A_creeper_chases_at_its_melee_attack_speed()
    {
        var fx = new IntentTestFixture();
        Player(fx, 0.5f);
        var system = new CreeperSystem(fx.World, fx.Players, new EntityRuntime(), fx.Context.ItemPalette,
            fx.Context.EnvironmentPolicies, ScriptedRandom.Scans());
        var id = system.SpawnCreeper(10.5f, Y, 0.5f);

        system.Tick(fx.Clock, fx.Players.Online);

        Assert.True(system.Stores.Positions.TryGet(id, out var pos));
        Assert.Equal(10.5f - 0.2f * 1.25f * GroundMobMovement.WalkStepPerSpeed, pos.X, 4);
    }

    [Fact]
    public void A_melee_chaser_stops_where_its_body_touches_the_players()
    {
        var fx = new IntentTestFixture();
        var player = Player(fx, 0.5f);
        var system = new ZombieSystem(fx.World, fx.Players, new EntityRuntime(), fx.Context.ItemPalette, ScriptedRandom.Scans());
        var id = system.SpawnZombie(3.5f, Y, 0.5f);

        for (var tick = 0; tick < 40; tick++)
        {
            fx.Clock.Advance();
            system.Tick(fx.Clock, fx.Players.Online);
        }

        Assert.True(system.Stores.Positions.TryGet(id, out var pos));
        // Half the zombie's 0.6 width plus half the player's 0.6: the bodies touch 0.6 apart.
        Assert.Equal(player.PositionX + 0.6f, pos.X, 4);
    }

    [Fact]
    public void A_target_beyond_the_follow_range_is_kept_but_not_chased()
    {
        var fx = new IntentTestFixture();
        Player(fx, 0.5f);
        var system = new ZombieSystem(fx.World, fx.Players, new EntityRuntime(), fx.Context.ItemPalette, ScriptedRandom.Scans());
        var id = system.SpawnZombie(20.5f, Y, 0.5f); // within the zombie's target range 25, beyond its follow range 16

        system.Tick(fx.Clock, fx.Players.Online);

        Assert.True(system.ZombieStates.TryGet(id, out var state));
        Assert.NotNull(state.Target.PlayerRuntimeId);
        Assert.True(system.Stores.Positions.TryGet(id, out var pos));
        Assert.Equal(20.5f, pos.X, 4);
    }

    [Fact]
    public void A_golem_chases_its_attacker_within_its_follow_range_of_64()
    {
        var fx = new IntentTestFixture();
        var player = Player(fx, 0.5f);
        var system = new GolemSystem(fx.World, fx.Players, new EntityRuntime(), fx.Context.ItemPalette);
        var id = system.SpawnGolem(40.5f, Y, 0.5f); // beyond the 20 blocks the golem used to keep a target within

        Assert.True(system.TryApplyDamage(id, Zenith.Gameplay.Survival.DamageSource.MeleeFrom(player.RuntimeId), 1f, fx.Players.Online, fx.Clock.CurrentTick));
        system.Tick(fx.Clock, fx.Players.Online);

        Assert.True(system.Stores.Positions.TryGet(id, out var pos));
        // minecraft:movement 0.25 with melee_box_attack's default multiplier 1.
        Assert.Equal(40.5f - 0.25f * GroundMobMovement.WalkStepPerSpeed, pos.X, 4);
    }

    [Fact]
    public void A_cow_strolls_at_its_random_stroll_speed()
    {
        var fx = new IntentTestFixture();
        Player(fx, 8.5f); // a species with no player online does not think; this one is out of the cow's way
        var system = new CowSystem(fx.World, fx.Players, new EntityRuntime(), fx.Context.ItemPalette, new Random(3));
        var id = system.SpawnCow(0.5f, Y, 0.5f);

        system.Tick(fx.Clock, fx.Players.Online);

        Assert.True(system.Stores.Positions.TryGet(id, out var pos));
        var moved = MathF.Sqrt((pos.X - 0.5f) * (pos.X - 0.5f) + (pos.Z - 0.5f) * (pos.Z - 0.5f));
        Assert.Equal(0.25f * 0.8f * GroundMobMovement.WalkStepPerSpeed, moved, 4);
    }

    private static Zenith.Player.Player Player(IntentTestFixture fx, float x)
    {
        var player = fx.AddInGamePlayer("target");
        player.PositionX = x;
        player.PositionY = Y;
        player.PositionZ = 0.5f;
        return player;
    }
}
