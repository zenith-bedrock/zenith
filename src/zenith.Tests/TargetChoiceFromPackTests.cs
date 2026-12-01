using Xunit;
using Zenith.Ecs;
using Zenith.Gameplay.Entities;
using Zenith.World;

namespace Zenith.Tests;

/// <summary>
/// ADR §228: target choice is the pack's <c>nearest_attackable_target</c>, run as Falcon's goal runs it. The profiles are the pack's;
/// a target out of sight for longer than the forget time is dropped, and one seen again is kept; a player out of range is not chosen;
/// a mob without a target looks for one with a 1 in scan_interval chance, and one with a target reselects every scan_interval ticks.
/// </summary>
public sealed class TargetChoiceFromPackTests
{
    private const int Y = Blocks.FlatSpawnY;

    [Fact]
    public void The_profiles_are_the_packs()
    {
        // Zombie: within_radius 25, the player entry's max_dist 35, must_see, must_see_forget_duration 17 s, reselect_targets.
        Assert.Equal(new TargetingProfile(25f, 35f, true, 340, true, 10), MobDefinitions.Zombie.Targeting);
        // Skeleton: no radius, so follow_range's default 16; must_see; the default 3 s forget; reselect_targets.
        Assert.Equal(new TargetingProfile(16f, 16f, true, 60, true, 10), MobDefinitions.Skeleton.Targeting);
        Assert.Equal(new TargetingProfile(16f, 16f, true, 60, false, 10), MobDefinitions.Creeper.Targeting);
        // Spider: the component lives in minecraft:spider_hostile.
        Assert.Equal(new TargetingProfile(16f, 16f, true, 60, false, 10), MobDefinitions.Spider.Targeting);
        // The golem and the enderman pick targets their own way (provoked, aggravated).
        Assert.Null(MobDefinitions.Golem.Targeting);
        Assert.Null(MobDefinitions.Enderman.Targeting);
    }

    [Fact]
    public void A_target_unseen_for_longer_than_the_forget_time_is_dropped()
    {
        var fx = new IntentTestFixture();
        var player = Player(fx, "hiding", 6.5f);
        var (selector, mob) = Selector(fx, MobDefinitions.Creeper, ScriptedRandom.Scans());
        var selection = default(TargetSelection);
        Assert.Same(player, selector.Select(mob, ref selection, fx.Players.Online));

        Wall(fx, 3);
        for (var tick = 1; tick <= 60; tick++)
            Assert.Same(player, selector.Select(mob, ref selection, fx.Players.Online)); // 60 unseen ticks: not yet more than 60
        Assert.Null(selector.Select(mob, ref selection, fx.Players.Online));
        Assert.Null(selection.PlayerRuntimeId);
    }

    [Fact]
    public void A_target_seen_again_before_the_forget_time_is_kept()
    {
        var fx = new IntentTestFixture();
        var player = Player(fx, "peeking", 6.5f);
        var (selector, mob) = Selector(fx, MobDefinitions.Creeper, ScriptedRandom.Scans());
        var selection = default(TargetSelection);
        Assert.Same(player, selector.Select(mob, ref selection, fx.Players.Online));

        Wall(fx, 3);
        for (var tick = 1; tick <= 59; tick++) selector.Select(mob, ref selection, fx.Players.Online);
        Assert.Equal(59, selection.UnseenTicks);

        Wall(fx, 3, Blocks.Air);
        Assert.Same(player, selector.Select(mob, ref selection, fx.Players.Online));
        Assert.Equal(0, selection.UnseenTicks);

        Wall(fx, 3);
        for (var tick = 1; tick <= 60; tick++)
            Assert.Same(player, selector.Select(mob, ref selection, fx.Players.Online));
    }

    [Fact]
    public void A_player_outside_the_range_is_not_chosen()
    {
        var fx = new IntentTestFixture();
        var player = Player(fx, "far", 17.5f); // 17 blocks from the creeper: beyond its 16
        var (selector, mob) = Selector(fx, MobDefinitions.Creeper, ScriptedRandom.Scans());
        var selection = default(TargetSelection);
        Assert.Null(selector.Select(mob, ref selection, fx.Players.Online));

        player.PositionX = 15.5f;
        Assert.Same(player, selector.Select(mob, ref selection, fx.Players.Online));
    }

    [Fact]
    public void A_zombie_chooses_a_player_within_max_dist_but_keeps_one_only_within_its_radius()
    {
        var fx = new IntentTestFixture();
        var player = Player(fx, "between", 30.5f); // within the player entry's max_dist 35, beyond within_radius 25
        var random = ScriptedRandom.Scans();
        var (selector, mob) = Selector(fx, MobDefinitions.Zombie, random);
        var selection = default(TargetSelection);
        Assert.Same(player, selector.Select(mob, ref selection, fx.Players.Online));

        random.Result = 1; // no scan this tick: only the keep rule decides
        Assert.Null(selector.Select(mob, ref selection, fx.Players.Online));

        player.PositionX = 20.5f;
        random.Result = 0;
        Assert.Same(player, selector.Select(mob, ref selection, fx.Players.Online));
        random.Result = 1;
        Assert.Same(player, selector.Select(mob, ref selection, fx.Players.Online));
    }

    [Fact]
    public void A_mob_without_a_target_scans_with_a_one_in_scan_interval_chance()
    {
        var fx = new IntentTestFixture();
        var player = Player(fx, "near", 4.5f);
        var random = ScriptedRandom.Scans();
        random.Result = 3; // the draw in [0, 10) is not 0: no scan
        var (selector, mob) = Selector(fx, MobDefinitions.Zombie, random);
        var selection = default(TargetSelection);

        Assert.Null(selector.Select(mob, ref selection, fx.Players.Online));
        Assert.Equal([10], random.Bounds);

        random.Result = 0;
        Assert.Same(player, selector.Select(mob, ref selection, fx.Players.Online));

        // A mob that keeps its target draws nothing.
        selector.Select(mob, ref selection, fx.Players.Online);
        Assert.Equal([10, 10], random.Bounds);
    }

    [Fact]
    public void A_mob_that_reselects_switches_to_a_nearer_player_every_scan_interval_ticks()
    {
        var fx = new IntentTestFixture();
        var first = Player(fx, "first", 10.5f);
        var (zombie, zombieAt) = Selector(fx, MobDefinitions.Zombie, ScriptedRandom.Scans());
        var (creeper, creeperAt) = Selector(fx, MobDefinitions.Creeper, ScriptedRandom.Scans());
        var zombieSelection = default(TargetSelection);
        var creeperSelection = default(TargetSelection);
        Assert.Same(first, zombie.Select(zombieAt, ref zombieSelection, fx.Players.Online));
        Assert.Same(first, creeper.Select(creeperAt, ref creeperSelection, fx.Players.Online));

        var second = Player(fx, "second", 3.5f);
        for (var tick = 1; tick <= 9; tick++)
            Assert.Same(first, zombie.Select(zombieAt, ref zombieSelection, fx.Players.Online));
        Assert.Same(second, zombie.Select(zombieAt, ref zombieSelection, fx.Players.Online));

        // The creeper's pack component has no reselect_targets: it keeps its first target.
        for (var tick = 1; tick <= 30; tick++)
            Assert.Same(first, creeper.Select(creeperAt, ref creeperSelection, fx.Players.Online));
    }

    [Fact]
    public void A_zombie_forgets_a_hidden_player_after_seventeen_seconds()
    {
        var fx = new IntentTestFixture();
        var player = Player(fx, "hidden", 6.5f);
        var system = new ZombieSystem(fx.World, fx.Players, new EntityRuntime(), fx.Context.ItemPalette, ScriptedRandom.Scans());
        var id = system.SpawnZombie(0.5f, Y, 0.5f);
        system.Tick(fx.Clock, fx.Players.Online);
        Assert.Equal(player.RuntimeId, Target(system, id));

        // A ring of walls around the zombie's cell: it can neither walk out nor see out, and keeps the target for 340 unseen ticks.
        for (var x = -1; x <= 1; x++)
            for (var z = -1; z <= 1; z++)
                if (x != 0 || z != 0) Wall(fx, x, Blocks.Stone, z);
        for (var tick = 1; tick <= 340; tick++) system.Tick(fx.Clock, fx.Players.Online);
        Assert.Equal(player.RuntimeId, Target(system, id));

        system.Tick(fx.Clock, fx.Players.Online);
        Assert.Null(Target(system, id));
    }

    private static long? Target(ZombieSystem system, EntityId id)
    {
        Assert.True(system.ZombieStates.TryGet(id, out var state));
        return state.Target.PlayerRuntimeId;
    }

    private static Zenith.Player.Player Player(IntentTestFixture fx, string name, float x)
    {
        var player = fx.AddInGamePlayer(name);
        player.PositionX = x;
        player.PositionY = Y;
        player.PositionZ = 0.5f;
        return player;
    }

    /// <summary>A mob of <paramref name="definition"/> standing at (0.5, Y, 0.5), choosing with the species' profile.</summary>
    private static (MobTargetSelector Selector, Position At) Selector(IntentTestFixture fx, MobDefinition definition, Random random)
    {
        var body = new GroundMobBody(fx.World, new EntityRuntime());
        var selector = new MobTargetSelector(body, fx.Players, definition.Targeting!, definition.CollisionBox.Height * MobCore.EyeHeightFraction, random);
        return (selector, new Position { X = 0.5f, Y = Y, Z = 0.5f });
    }

    /// <summary>A two-high wall cell at (<paramref name="x"/>, <paramref name="z"/>) between the mob's and the player's eyes.</summary>
    private static void Wall(IntentTestFixture fx, int x, int? block = null, int z = 0)
    {
        for (var y = Y; y <= Y + 2; y++) fx.World.SetBlock(x, y, z, block ?? Blocks.Stone);
    }
}

/// <summary>
/// A random whose <see cref="Random.Next(int)"/> returns <see cref="Result"/> and records its bound, for the 1 in scan_interval draw of
/// ADR §228: 0 means the scan happens.
/// </summary>
sealed class ScriptedRandom : Random
{
    public int Result;
    public List<int> Bounds { get; } = [];

    private ScriptedRandom() { }

    /// <summary>Every other draw (<c>NextSingle</c>, <c>Next(min, max)</c>, ...) comes from a random seeded with <paramref name="seed"/>.</summary>
    private ScriptedRandom(int seed) : base(seed) { }

    /// <summary>Every scan happens, so a mob without a target looks for one every tick.</summary>
    public static ScriptedRandom Scans() => new();

    /// <summary>Every scan happens; the other draws are those of a random seeded with <paramref name="seed"/>.</summary>
    public static ScriptedRandom Scans(int seed) => new(seed);

    public override int Next(int maxValue)
    {
        Bounds.Add(maxValue);
        return Result;
    }
}
