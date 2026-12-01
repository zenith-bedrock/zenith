using Xunit;
using Zenith.Gameplay.Survival;
using Zenith.World;

namespace Zenith.Tests;

/// <summary>
/// ADR §189: a cell has two block layers, as Bedrock stores and sends them. The liquid layer holds the water of a waterlogged block; it is
/// saved with the column, sent to clients as the subchunk's second storage, and follows the main block when that changes.
/// </summary>
public sealed class BlockLayerTests
{
    private const int X = 3, Y = -60, Z = 5;

    private static int Block(string name)
    {
        Assert.True(Blocks.TryGetDefaultRuntimeId(name, out var rid), name);
        return rid;
    }

    private static int Water => Block("minecraft:water");

    [Fact]
    public void Which_blocks_hold_water_comes_from_BDS()
    {
        Assert.True(Blocks.CanHoldWater(Block("minecraft:oak_fence")));
        Assert.True(Blocks.CanHoldWater(Block("minecraft:campfire")));
        Assert.True(Blocks.CanHoldWater(Block("minecraft:chest")));
        Assert.False(Blocks.CanHoldWater(Blocks.Stone));
        Assert.False(Blocks.CanHoldWater(Blocks.Air));
        Assert.False(Blocks.CanHoldWater(Block("minecraft:torch")));
        Assert.True((Blocks.WaterContactOf(Block("minecraft:torch")) & WaterContact.Drops) != 0); // water washes a torch off, dropping it
        Assert.True((Blocks.WaterContactOf(Blocks.Stone) & WaterContact.Blocks) != 0);
    }

    [Fact]
    public void Only_a_block_that_holds_water_takes_it_and_only_water_goes_in()
    {
        var fx = new IntentTestFixture();
        fx.World.SetBlock(X, Y, Z, Block("minecraft:oak_fence"));
        fx.World.SetBlock(X + 1, Y, Z, Blocks.Stone);

        Assert.True(fx.World.TrySetLiquid(X, Y, Z, Water));
        Assert.Equal(Water, fx.World.GetBlock(X, Y, Z, BlockLayer.Liquid));
        Assert.Equal(Block("minecraft:oak_fence"), fx.World.GetBlock(X, Y, Z));
        Assert.Equal(FluidType.Water, fx.World.FluidAt(X, Y, Z));

        Assert.False(fx.World.TrySetLiquid(X + 1, Y, Z, Water));                     // stone holds no water
        Assert.False(fx.World.TrySetLiquid(X, Y, Z, Block("minecraft:lava")));       // the liquid layer holds water only
        Assert.Equal(Blocks.Air, fx.World.GetBlock(X + 1, Y, Z, BlockLayer.Liquid));

        Assert.True(fx.World.TrySetLiquid(X, Y, Z, Blocks.Air));
        Assert.Equal(FluidType.None, fx.World.FluidAt(X, Y, Z));
    }

    [Fact]
    public void The_water_stays_when_its_block_goes_and_is_gone_under_a_block_that_cannot_hold_it()
    {
        var fx = new IntentTestFixture();
        fx.World.SetBlock(X, Y, Z, Block("minecraft:oak_fence"));
        Assert.True(fx.World.TrySetLiquid(X, Y, Z, Water));

        Assert.True(fx.World.TrySetBlock(X, Y, Z, Blocks.Air));
        Assert.Equal(Water, fx.World.GetBlock(X, Y, Z));
        Assert.Equal(Blocks.Air, fx.World.GetBlock(X, Y, Z, BlockLayer.Liquid));

        fx.World.SetBlock(X, Y, Z, Block("minecraft:oak_fence"));
        Assert.True(fx.World.TrySetLiquid(X, Y, Z, Water));
        Assert.True(fx.World.TrySetBlock(X, Y, Z, Blocks.Stone));
        Assert.Equal(Blocks.Stone, fx.World.GetBlock(X, Y, Z));
        Assert.Equal(Blocks.Air, fx.World.GetBlock(X, Y, Z, BlockLayer.Liquid));

        // A block that also holds water keeps it (one waterloggable block replaced by another).
        fx.World.SetBlock(X, Y, Z, Block("minecraft:oak_fence"));
        Assert.True(fx.World.TrySetLiquid(X, Y, Z, Water));
        Assert.True(fx.World.TrySetBlock(X, Y, Z, Block("minecraft:campfire")));
        Assert.Equal(Water, fx.World.GetBlock(X, Y, Z, BlockLayer.Liquid));
    }

    [Fact]
    public void The_liquid_layer_is_saved_with_the_column_and_old_blobs_still_load()
    {
        var fx = new IntentTestFixture();
        fx.World.SetBlock(X, Y, Z, Block("minecraft:oak_fence"));
        Assert.True(fx.World.TrySetLiquid(X, Y, Z, Water));
        var column = Column(fx);

        var bytes = ColumnCodec.Encode(column, fx.Context.BlockPalette);
        var decoded = ColumnCodec.Decode(bytes, column.Coord, 0, fx.Context.BlockPalette);
        Assert.Equal(Water, decoded.Get(X, Y, Z, BlockLayer.Liquid));
        Assert.Equal(Block("minecraft:oak_fence"), decoded.Get(X, Y, Z));

        // A version 2 blob is a version 3 blob without the liquid sections (an empty list is one 0 byte at the end).
        Assert.True(fx.World.TrySetLiquid(X, Y, Z, Blocks.Air));
        var v3 = ColumnCodec.Encode(Column(fx), fx.Context.BlockPalette);
        Assert.Equal(0, v3[^1]);
        var v2 = v3[..^1];
        v2[2] = 2;
        var old = ColumnCodec.Decode(v2, column.Coord, 0, fx.Context.BlockPalette);
        Assert.Equal(Block("minecraft:oak_fence"), old.Get(X, Y, Z));
        Assert.False(old.HasLiquidLayer);
    }

    [Fact]
    public void A_subchunk_with_held_water_is_sent_with_two_storages()
    {
        var fx = new IntentTestFixture();
        fx.World.SetBlock(X, Y, Z, Blocks.Stone);
        var column = Column(fx);
        var before = column.GetWire();
        Assert.Equal(1, FirstSubChunkLayers(before));

        fx.World.SetBlock(X, DimensionHeight.Overworld.MinY, Z, Block("minecraft:oak_fence"));
        Assert.True(fx.World.TrySetLiquid(X, DimensionHeight.Overworld.MinY, Z, Water));
        var after = column.GetWire();
        Assert.True(after.Version > before.Version);
        Assert.Equal(2, FirstSubChunkLayers(after));
    }

    [Fact]
    public void A_body_in_a_waterlogged_block_is_put_out()
    {
        var fx = new IntentTestFixture();
        fx.World.SetBlock(X, Y, Z, Block("minecraft:oak_fence"));
        Assert.True(fx.World.TrySetLiquid(X, Y, Z, Water));

        Assert.Equal(Burning.Extinguish, Burning.ContactAt(fx.World, X + 0.5f, Y, Z + 0.5f));
    }

    private static WorldColumn Column(IntentTestFixture fx)
    {
        WorldColumn? found = null;
        fx.World.ForEachLoadedColumn(c => { if (c.Coord == new ChunkCoord(0, 0)) found = c; });
        return found ?? throw new InvalidOperationException("column (0, 0) is not loaded");
    }

    // Subchunk header: version byte, storage count, absolute y.
    private static int FirstSubChunkLayers(WirePayload wire)
    {
        Assert.Equal(SubChunkWire.Version, wire.Payload[0]);
        return wire.Payload[1];
    }
}
