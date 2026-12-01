using BenchmarkDotNet.Attributes;
using Zenith.Gameplay.Entities;
using Zenith.World;

namespace Zenith.Benchmarks;

/// <summary>
/// ADR §231: the cost of one path search on flat resident ground, and its allocations (none expected). Each case is one
/// <see cref="PathFinder.FindPath"/> (or the straight-line test the navigator tries first) for a zombie-sized walker with a follow range
/// of 16 (256 node expansions at most):
/// <list type="bullet">
/// <item><see cref="OpenField"/>: the straight-line check over 16 blocks, the common case that needs no search;</item>
/// <item><see cref="WallDetour"/>: 16 blocks with a nine-block wall between, walked round;</item>
/// <item><see cref="Maze"/>: three staggered walls, a winding route;</item>
/// <item><see cref="Unreachable"/>: a target sealed in a box, which spends the whole node budget and returns a partial path.</item>
/// </list>
/// Run short (`--filter *Pathfinding* --job short`); searches a second is one over the mean.
/// </summary>
[MemoryDiagnoser]
public class PathfindingBenchmarks
{
    private const int Y = Blocks.FlatSpawnY;

    private PathFinder _open = null!, _wall = null!, _maze = null!, _sealed = null!;
    private MobPath _path;
    private PathRequest _request;

    [GlobalSetup]
    public void Setup()
    {
        Blocks.EnsureLoadedEmbedded();
        var navigation = MobDefinitions.Zombie.Navigation!;
        _request = new PathRequest(16.5f, Y, 8.5f, 0.5f, Y, 8.5f, navigation, 2, false, false, MobNavigator.ExpansionsFor(16f));

        _open = new PathFinder(FlatWorld());

        var wall = FlatWorld();
        Fill(wall, 8, 4, 8, 12, Blocks.Stone);
        _wall = new PathFinder(wall);

        var maze = FlatWorld();
        Fill(maze, 12, 0, 12, 11, Blocks.Stone);
        Fill(maze, 8, 5, 8, 16, Blocks.Stone);
        Fill(maze, 4, 0, 4, 11, Blocks.Stone);
        _maze = new PathFinder(maze);

        var sealedBox = FlatWorld();
        Fill(sealedBox, -1, 7, -1, 10, Blocks.Stone);
        Fill(sealedBox, 2, 7, 2, 10, Blocks.Stone);
        Fill(sealedBox, -1, 7, 2, 7, Blocks.Stone);
        Fill(sealedBox, -1, 10, 2, 10, Blocks.Stone);
        _sealed = new PathFinder(sealedBox);

        // The first search on each finder classifies the block states it meets; measure the steady state after it.
        foreach (var finder in new[] { _wall, _maze, _sealed }) finder.FindPath(_request, ref _path);
    }

    [Benchmark]
    public bool OpenField() => _open.IsWalkableLine(_request);

    [Benchmark]
    public bool WallDetour() => _wall.FindPath(_request, ref _path);

    [Benchmark]
    public bool Maze() => _maze.FindPath(_request, ref _path);

    [Benchmark]
    public bool Unreachable() => _sealed.FindPath(_request, ref _path);

    private static global::Zenith.World.World FlatWorld()
    {
        var world = new global::Zenith.World.World(new InMemoryChunkStorage());
        for (var cx = -1; cx <= 2; cx++)
            for (var cz = -1; cz <= 2; cz++)
                world.GetOrCreateColumnAsync(cx, cz).AsTask().GetAwaiter().GetResult();
        return world;
    }

    /// <summary>A wall three blocks high over the cells from (x0, z0) to (x1, z1).</summary>
    private static void Fill(global::Zenith.World.World world, int x0, int z0, int x1, int z1, int block)
    {
        for (var x = x0; x <= x1; x++)
            for (var z = z0; z <= z1; z++)
                for (var y = Y; y <= Y + 2; y++)
                    world.SetBlock(x, y, z, block);
    }
}
