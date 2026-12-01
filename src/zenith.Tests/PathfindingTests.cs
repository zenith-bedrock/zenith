using Xunit;
using Zenith.Ecs;
using Zenith.Gameplay.Entities;
using Zenith.World;

namespace Zenith.Tests;

/// <summary>
/// ADR §231: mobs walk paths from their pack navigation, found by Falcon's A* over Zenith's body rules. The search tests run the finder
/// on the test world's flat ground (feet at <see cref="Y"/>, resident within one chunk of the origin); the system tests run species.
/// </summary>
public sealed class PathfindingTests
{
    private const int Y = Blocks.FlatSpawnY;

    private static NavigationProfile Zombie => MobDefinitions.Zombie.Navigation!;
    private static NavigationProfile Skeleton => MobDefinitions.Skeleton.Navigation!;
    private static NavigationProfile Creeper => MobDefinitions.Creeper.Navigation!;
    private static NavigationProfile Spider => MobDefinitions.Spider.Navigation!;
    private static NavigationProfile Golem => MobDefinitions.Golem.Navigation!;

    private static PathRequest Request(
        float startX, float startZ, float targetX, float targetZ, NavigationProfile navigation, int startY = Y, int targetY = Y, int cells = 2,
        bool avoidSun = false) =>
        new(startX, startY, startZ, targetX, targetY, targetZ, navigation, cells, false, avoidSun, 1024);

    private static MobPath Find(PathFinder finder, in PathRequest request)
    {
        var path = new MobPath();
        finder.FindPath(request, ref path);
        return path;
    }

    private static void Fill(IntentTestFixture fx, int x0, int y0, int z0, int x1, int y1, int z1, int block)
    {
        for (var x = x0; x <= x1; x++)
            for (var y = y0; y <= y1; y++)
                for (var z = z0; z <= z1; z++)
                    fx.World.SetBlock(x, y, z, block);
    }

    /// <summary>Every point of the path, a tenth of a block apart, from the start through each waypoint.</summary>
    private static IEnumerable<(float X, float Y, float Z)> Walk(in PathRequest request, MobPath path)
    {
        var points = new List<(float, float, float)>();
        float x = request.StartX, y = request.StartY, z = request.StartZ;
        for (var i = 0; i < path.Count; i++)
        {
            var w = path[i];
            var length = MathF.Sqrt((w.X - x) * (w.X - x) + (w.Z - z) * (w.Z - z) + (w.Y - y) * (w.Y - y));
            var steps = Math.Max(1, (int)(length * 10));
            for (var s = 0; s <= steps; s++)
                points.Add((x + (w.X - x) * s / steps, y + (w.Y - y) * s / steps, z + (w.Z - z) * s / steps));
            (x, y, z) = (w.X, w.Y, w.Z);
        }
        return points;
    }

    [Fact]
    public void The_navigation_profiles_are_the_packs()
    {
        // zombie: navigation.walk can_break_doors, is_amphibious, can_pass_doors; skeleton: avoid_sun (and flee_sun), avoid_water,
        // is_amphibious; creeper: can_path_over_water; spider: navigation.climb can_path_over_water; golem: avoid_water,
        // avoid_damage_blocks and a preferred_path.
        Assert.Equal(new NavigationProfile(false, false, false, false, false, true, true, false, true, true, 3), Zombie);
        Assert.Equal(new NavigationProfile(false, true, true, false, false, true, true, false, false, true, 3), Skeleton);
        Assert.Equal(new NavigationProfile(false, false, false, false, true, false, true, false, false, true, 3), Creeper);
        Assert.Equal(new NavigationProfile(true, false, false, false, true, false, true, false, false, true, 3), Spider);
        Assert.True(Golem.AvoidWater && Golem.AvoidDamageBlocks && !Golem.CanPathOverWater);
        Assert.Equal(1.5f, Golem.Preferred!.DefaultBlockCost);
        Assert.Equal(5f, Golem.Preferred.JumpCost);
        Assert.Equal(0f, Golem.Preferred.BlockCosts["minecraft:grass_path"]);
        Assert.Equal(1, GroundMobMovement.BodyCellsFor(MobDefinitions.Spider.CollisionBox.Height));
        Assert.Equal(2, GroundMobMovement.BodyCellsFor(MobDefinitions.Zombie.CollisionBox.Height));
        Assert.Equal(3, GroundMobMovement.BodyCellsFor(MobDefinitions.Golem.CollisionBox.Height));
    }

    [Fact]
    public void Open_ground_is_a_straight_line_and_a_wall_is_walked_round()
    {
        var fx = new IntentTestFixture();
        var finder = new PathFinder(fx.World);
        var request = Request(8.5f, 0.5f, 0.5f, 0.5f, Zombie);
        Assert.True(finder.IsWalkableLine(request));

        Fill(fx, 4, Y, -4, 4, Y + 2, 4, Blocks.Stone);
        Assert.False(finder.IsWalkableLine(request));
        var path = Find(finder, request);

        Assert.True(path.ReachesTarget);
        Assert.Equal((0.5f, 0.5f), (path.Last.X, path.Last.Z));
        Assert.DoesNotContain(Walk(request, path), p => (int)MathF.Floor(p.X) == 4 && p.Z is >= -4 and < 5);
    }

    [Fact]
    public void A_path_steps_up_one_block_and_takes_a_drop_of_three_but_not_of_four()
    {
        var fx = new IntentTestFixture();
        var finder = new PathFinder(fx.World);
        Fill(fx, 5, Y, -2, 8, Y, 2, Blocks.Stone); // a one-block platform
        var up = Find(finder, Request(0.5f, 0.5f, 6.5f, 0.5f, Zombie, targetY: Y + 1));
        Assert.True(up.ReachesTarget);
        Assert.Equal(Y + 1, up.Last.Y);

        Fill(fx, -10, Y, -10, -10, Y + 2, -10, Blocks.Stone); // a pillar three high
        Assert.True(Find(finder, Request(-9.5f, -9.5f, -4.5f, -9.5f, Zombie, startY: Y + 3)).ReachesTarget);

        Fill(fx, -10, Y + 3, -10, -10, Y + 3, -10, Blocks.Stone); // four high: the drop is too deep
        Assert.False(Find(finder, Request(-9.5f, -9.5f, -4.5f, -9.5f, Zombie, startY: Y + 4)).ReachesTarget);
    }

    [Fact]
    public void A_species_that_avoids_water_will_not_cross_it_and_one_that_paths_over_it_does()
    {
        var fx = new IntentTestFixture();
        var finder = new PathFinder(fx.World);
        Fill(fx, 3, Y - 1, -16, 5, Y - 1, 31, Blocks.Water); // a channel across the whole test world

        Assert.True(Find(finder, Request(0.5f, 0.5f, 8.5f, 0.5f, Creeper)).ReachesTarget);
        Assert.False(Find(finder, Request(0.5f, 0.5f, 8.5f, 0.5f, Skeleton)).ReachesTarget);
    }

    [Fact]
    public void Lava_is_never_walked_and_a_bridge_is_taken_instead()
    {
        var fx = new IntentTestFixture();
        var finder = new PathFinder(fx.World);
        Fill(fx, 3, Y - 1, -16, 5, Y - 1, 31, Blocks.Lava);
        var request = Request(0.5f, 0.5f, 8.5f, 0.5f, Zombie);
        Assert.False(Find(finder, request).ReachesTarget);

        Fill(fx, 3, Y - 1, 6, 5, Y - 1, 6, Blocks.Stone); // a bridge
        var path = Find(finder, request);
        Assert.True(path.ReachesTarget);
        Assert.DoesNotContain(Walk(request, path),
            p => Blocks.FluidOf(fx.World.GetBlock((int)MathF.Floor(p.X), Y - 1, (int)MathF.Floor(p.Z))) == FluidType.Lava);
    }

    [Fact]
    public void A_golem_keeps_off_damaging_blocks_that_a_zombie_crosses_at_a_cost()
    {
        Assert.True(Blocks.TryGetDefaultRuntimeId("minecraft:magma", out var magma));
        (IntentTestFixture Fx, PathFinder Finder) Field(int bridgeZ)
        {
            var fx = new IntentTestFixture();
            Fill(fx, 3, Y - 1, -16, 5, Y - 1, 31, magma);
            Fill(fx, 3, Y - 1, bridgeZ, 5, Y - 1, bridgeZ, Blocks.Stone); // a safe crossing to the side
            return (fx, new PathFinder(fx.World));
        }
        bool OnMagma(IntentTestFixture fx, (float X, float Y, float Z) p) =>
            fx.World.GetBlock((int)MathF.Floor(p.X), Y - 1, (int)MathF.Floor(p.Z)) == magma;

        // Three magma cells cost 3 × 80 over the walk, less than a fourteen-block detour each way: the zombie walks over them.
        var far = Field(14);
        var zombieRequest = Request(0.5f, 0.5f, 8.5f, 0.5f, Zombie);
        var zombie = Find(far.Finder, zombieRequest);
        Assert.True(zombie.ReachesTarget);
        Assert.Contains(Walk(zombieRequest, zombie), p => OnMagma(far.Fx, p));

        // The golem avoids damaging blocks: it takes the bridge.
        var near = Field(3);
        var golemRequest = Request(0.5f, 0.5f, 8.5f, 0.5f, Golem, cells: 3);
        var golem = Find(near.Finder, golemRequest);
        Assert.True(golem.ReachesTarget);
        Assert.DoesNotContain(Walk(golemRequest, golem), p => OnMagma(near.Fx, p));
    }

    [Fact]
    public void A_spider_climbs_a_wall_that_a_zombie_cannot_get_over()
    {
        var fx = new IntentTestFixture();
        var finder = new PathFinder(fx.World);
        Fill(fx, 6, Y, -2, 10, Y + 2, 2, Blocks.Stone); // a platform three high, no steps

        Assert.True(Find(finder, Request(2.5f, 0.5f, 8.5f, 0.5f, Spider, targetY: Y + 3, cells: 1)).ReachesTarget);
        Assert.False(Find(finder, Request(2.5f, 0.5f, 8.5f, 0.5f, Zombie, targetY: Y + 3)).ReachesTarget);
    }

    [Fact]
    public void A_closed_door_is_a_wall_and_an_open_one_is_a_way()
    {
        var fx = new IntentTestFixture();
        var finder = new PathFinder(fx.World);
        Fill(fx, 4, Y, -16, 4, Y + 2, 31, Blocks.Stone);
        Assert.True(Blocks.TryGetDefaultRuntimeId("minecraft:wooden_door", out var closed));
        var open = closed;
        Assert.True(Blocks.Catalog.States.TrySet(ref open, StateKeys.Open, true));
        Fill(fx, 4, Y, 0, 4, Y + 1, 0, closed);
        var request = Request(0.5f, 0.5f, 8.5f, 0.5f, Zombie);
        Assert.False(Find(finder, request).ReachesTarget);

        Fill(fx, 4, Y, 0, 4, Y + 1, 0, open);
        Assert.True(Find(finder, request).ReachesTarget);
        // A species that cannot pass doors keeps out of the doorway even when it is open.
        Assert.False(Find(finder, Request(0.5f, 0.5f, 8.5f, 0.5f, Zombie with { CanPassDoors = false })).ReachesTarget);
    }

    [Fact]
    public void Unknown_columns_are_never_entered()
    {
        var fx = new IntentTestFixture(residentRadius: 0); // only the chunk at the origin, x and z 0..15
        var finder = new PathFinder(fx.World);
        var request = Request(2.5f, 2.5f, 24.5f, 2.5f, Zombie);
        var path = Find(finder, request);

        Assert.False(path.ReachesTarget);
        Assert.All(Walk(request, path), p => Assert.InRange(p.X, 0f, 16f));
    }

    [Fact]
    public void A_mob_that_avoids_the_sun_stays_in_the_shade_by_day()
    {
        var fx = new IntentTestFixture();
        var finder = new PathFinder(fx.World);
        Fill(fx, -3, Y + 3, -3, 3, Y + 3, 3, Blocks.Stone); // a roof over the start
        var shaded = Request(0.5f, 0.5f, 10.5f, 0.5f, Skeleton, avoidSun: true);
        var path = Find(finder, shaded);

        Assert.False(path.ReachesTarget);
        Assert.All(Walk(shaded, path), p => Assert.InRange(p.X, -3f, 4f));
        Assert.True(Find(finder, Request(0.5f, 0.5f, 10.5f, 0.5f, Skeleton)).ReachesTarget);
        // Avoiding the sun applies by day, in clear weather, to a body not already in it.
        var clock = new Zenith.Gameplay.Runtime.GameClock();
        Assert.True(MobNavigator.AvoidsSun(Skeleton, fx.World, clock.WorldTime, 0.5f, Y, 0.5f));
        Assert.False(MobNavigator.AvoidsSun(Skeleton, fx.World, clock.WorldTime, 10.5f, Y, 0.5f));
        Assert.False(MobNavigator.AvoidsSun(Skeleton, fx.World, 13000, 0.5f, Y, 0.5f));
        Assert.False(MobNavigator.AvoidsSun(Zombie, fx.World, clock.WorldTime, 0.5f, Y, 0.5f));
    }

    [Fact]
    public void A_finder_starts_four_searches_a_tick()
    {
        var finder = new PathFinder(new IntentTestFixture().World);
        for (var i = 0; i < PathFinder.MaxSearchesPerTick; i++) Assert.True(finder.TryReserveSearch(5));
        Assert.False(finder.TryReserveSearch(5));
        Assert.True(finder.TryReserveSearch(6));
    }

    [Fact]
    public void A_search_allocates_nothing()
    {
        var fx = new IntentTestFixture();
        var finder = new PathFinder(fx.World);
        Fill(fx, 4, Y, -4, 4, Y + 2, 4, Blocks.Stone);
        var request = Request(8.5f, 0.5f, 0.5f, 0.5f, Zombie);
        Find(finder, request); // the first search classifies the block states it meets

        var path = new MobPath();
        var before = GC.GetAllocatedBytesForCurrentThread();
        finder.FindPath(request, ref path);
        _ = finder.IsWalkableLine(request);
        Assert.Equal(before, GC.GetAllocatedBytesForCurrentThread());
        Assert.True(path.ReachesTarget);
    }

    [Fact]
    public void A_zombie_walks_round_a_wall_to_its_target_and_hits_it()
    {
        var fx = new IntentTestFixture();
        var player = fx.AddInGamePlayer("behind-the-wall");
        player.PositionX = 0.5f;
        player.PositionZ = 0.5f;
        var system = new ZombieSystem(fx.World, fx.Players, new EntityRuntime(), fx.Context.ItemPalette, ScriptedRandom.Scans());
        var id = system.SpawnZombie(8.5f, Y, 0.5f);
        system.Tick(fx.Clock, fx.Players.Online); // it sees the player before the wall goes up (ADR §228)
        Fill(fx, 4, Y, -4, 4, Y + 2, 4, Blocks.Stone);

        for (var tick = 0; tick < 200 && player.Health >= 20f; tick++)
        {
            fx.Clock.Advance();
            system.Tick(fx.Clock, fx.Players.Online);
        }

        Assert.True(system.Stores.Positions.TryGet(id, out var pos));
        Assert.True(MathF.Sqrt((pos.X - 0.5f) * (pos.X - 0.5f) + (pos.Z - 0.5f) * (pos.Z - 0.5f)) < 1.5f);
        Assert.True(player.Health < 20f);
    }

    [Fact]
    public void A_spider_climbs_to_a_player_on_a_platform()
    {
        var fx = new IntentTestFixture();
        var player = fx.AddInGamePlayer("on-the-platform");
        Fill(fx, 6, Y, -2, 10, Y + 2, 2, Blocks.Stone);
        player.PositionX = 8.5f;
        player.PositionY = Y + 3;
        player.PositionZ = 0.5f;
        var system = new SpiderSystem(fx.World, fx.Players, new EntityRuntime(), fx.Context.ItemPalette, ScriptedRandom.Scans());
        var id = system.SpawnSpider(2.5f, Y, 0.5f);

        for (var tick = 0; tick < 200; tick++)
        {
            fx.Clock.Advance();
            system.Tick(fx.Clock, fx.Players.Online);
        }

        Assert.True(system.Stores.Positions.TryGet(id, out var pos));
        Assert.Equal(Y + 3, pos.Y, 3);
        Assert.True(pos.X > 6f);
    }

    [Fact]
    public void A_target_sealed_in_a_box_gives_up_the_path_and_the_mob_waits()
    {
        var fx = new IntentTestFixture();
        var player = fx.AddInGamePlayer("sealed");
        player.PositionX = 0.5f;
        player.PositionZ = 0.5f;
        var system = new ZombieSystem(fx.World, fx.Players, new EntityRuntime(), fx.Context.ItemPalette, ScriptedRandom.Scans());
        var id = system.SpawnZombie(10.5f, Y, 0.5f);
        system.Tick(fx.Clock, fx.Players.Online);
        Fill(fx, -2, Y, -2, 2, Y + 2, 2, Blocks.Stone);
        Fill(fx, -1, Y, -1, 1, Y + 1, 1, Blocks.Air); // a hollow box three wide around the player

        for (var tick = 0; tick < 120; tick++)
        {
            fx.Clock.Advance();
            system.Tick(fx.Clock, fx.Players.Online);
        }
        Assert.True(system.Stores.Positions.TryGet(id, out var settled));
        for (var tick = 0; tick < 40; tick++)
        {
            fx.Clock.Advance();
            system.Tick(fx.Clock, fx.Players.Online);
        }

        Assert.True(system.Stores.Positions.TryGet(id, out var later));
        Assert.Equal((settled.X, settled.Z), (later.X, later.Z));
        Assert.True(later.X >= 3f); // outside the box
    }

    [Fact]
    public void A_moving_target_is_planned_for_at_most_once_per_re_path_timer()
    {
        var fx = new IntentTestFixture();
        var player = fx.AddInGamePlayer("runner");
        player.PositionX = 0.5f;
        player.PositionZ = -10.5f;
        var paths = new PathFinder(fx.World);
        var system = new ZombieSystem(fx.World, fx.Players, new EntityRuntime(), fx.Context.ItemPalette, ScriptedRandom.Scans(3), paths);
        system.SpawnZombie(12.5f, Y, -10.5f);
        system.Tick(fx.Clock, fx.Players.Online);
        Fill(fx, 6, Y, -15, 6, Y + 2, 4, Blocks.Stone); // no straight line from here on: every plan is a search

        const int ticks = 44;
        for (var tick = 0; tick < ticks; tick++)
        {
            player.PositionZ += 0.5f; // a new cell every other tick
            fx.Clock.Advance();
            system.Tick(fx.Clock, fx.Players.Online);
        }

        // The timer is 4 to 11 ticks: at most one plan per 4 ticks, plus the first.
        Assert.InRange(paths.Searches, 2, ticks / 4 + 1);
    }
}
