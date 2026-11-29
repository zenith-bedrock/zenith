using Xunit;
using Zenith.World;

namespace Zenith.Tests;

/// <summary>
/// ADR §183: on the game loop a column that is not resident is the edge of what is known. The loop never loads or generates it: reads
/// see an unbreakable solid block (collision stops, support holds, placement is refused), writes are refused, block entities are absent.
/// Off the loop (setup, tests, streaming) a missing column is still loaded on demand.
/// </summary>
public sealed class ResidentOnlyLoopReadsTests
{
    public ResidentOnlyLoopReadsTests() => Blocks.EnsureLoaded();

    [Fact]
    public void The_loop_reads_a_missing_column_as_the_unknown_edge_without_loading_it()
    {
        var world = new World.World(new InMemoryChunkStorage());
        using (WorldThread.EnterGameLoop())
        {
            Assert.Equal(World.World.UnknownEdgeRuntimeId, world.GetBlock(40, 64, 40));
            Assert.Null(world.GetBlockEntity(40, 64, 40));
            Assert.False(world.TrySetBlock(40, 64, 40, Blocks.Stone));
            Assert.False(world.RemoveBlockEntity(40, 64, 40, out _));
            world.MarkBlockEntityDirty(40, 40);
        }

        Assert.Equal(0, world.SyncLoadCount);
        Assert.Equal(0, world.LoadedColumnCount);
    }

    [Fact]
    public void The_unknown_edge_blocks_movement_supports_and_cannot_be_broken()
    {
        var edge = World.World.UnknownEdgeRuntimeId;
        Assert.True(Blocks.BlocksMovement(edge));
        Assert.True(Blocks.CanSupportGroundActor(edge));
        Assert.False(Blocks.IsAir(edge));
        Assert.False(Blocks.IsGravity(edge));
        Assert.Equal(FluidType.None, Blocks.FluidOf(edge));
    }

    [Fact]
    public void A_resident_column_reads_and_writes_normally_on_the_loop()
    {
        var world = new World.World(new InMemoryChunkStorage());
        world.SetBlock(1, 64, 1, Blocks.Dirt); // setup off the loop loads the column

        using (WorldThread.EnterGameLoop())
        {
            Assert.Equal(Blocks.Dirt, world.GetBlock(1, 64, 1));
            Assert.True(world.TrySetBlock(1, 64, 1, Blocks.Stone));
        }

        Assert.Equal(Blocks.Stone, world.GetBlock(1, 64, 1));
        Assert.Equal(1, world.SyncLoadCount);
    }

    [Fact]
    public void Off_the_loop_a_missing_column_is_still_loaded_on_demand()
    {
        var world = new World.World(new InMemoryChunkStorage());
        Assert.True(world.TrySetBlock(40, 64, 40, Blocks.Stone));
        Assert.Equal(Blocks.Stone, world.GetBlock(40, 64, 40));
        Assert.Equal(1, world.SyncLoadCount);
    }
}
