using Xunit;
using Zenith.Gameplay.Inventory;
using Zenith.Player;
using Zenith.World;

namespace Zenith.Tests;

/// <summary>ADR §188 (diagnosis S9): a block stack is its item form by construction, and there is one empty value.</summary>
public sealed class StackIdentityTests
{
    [Fact]
    public void Every_state_of_a_block_makes_the_same_stack()
    {
        var north = StackId.FromBlock(Blocks.ChestForFacing(Blocks.CardinalNorth));
        var east = StackId.FromBlock(Blocks.ChestForFacing(Blocks.CardinalEast));
        Assert.Equal(StackId.FromBlock(Blocks.Chest), north);
        Assert.Equal(north, east);
    }

    [Fact]
    public void A_block_stack_that_is_not_its_item_form_or_is_air_cannot_be_made()
    {
        var facing = Blocks.ChestForFacing(Blocks.CardinalNorth);
        if (facing != Blocks.Chest)
            Assert.Throws<ArgumentOutOfRangeException>(() => new StackId(StackKind.Block, facing));
        Assert.Throws<ArgumentOutOfRangeException>(() => new StackId(StackKind.Block, Blocks.Air));
    }

    [Fact]
    public void Empty_has_one_spelling()
    {
        Assert.Equal(StackId.Empty, StackId.FromBlock(Blocks.Air));
        Assert.Equal(default, StackId.Empty);
        Assert.True(StackId.Empty.IsEmpty);
        Assert.Equal(StackId.Empty, InventorySlot.Empty.Id);
        Assert.False(StackId.FromBlock(Blocks.Stone).IsEmpty);
    }

    /// <summary>
    /// S9: pickup merged chests by name while a click transfer required exact equality, so two stacks pickup would merge could refuse to
    /// merge by click. Both are the same stack now.
    /// </summary>
    [Fact]
    public void Stacks_that_pickup_merges_also_merge_by_click()
    {
        var fx = new IntentTestFixture();
        var player = fx.AddInGamePlayer("merger");
        player.Inventory.Clear();
        Assert.True(player.Inventory.TrySetBlock(0, Blocks.ChestForFacing(Blocks.CardinalNorth), 1));
        Assert.True(player.Inventory.TrySetBlock(1, Blocks.ChestForFacing(Blocks.CardinalEast), 1));
        var slots = new InventorySlots(fx.World, new ContainerAccessGuard(null));

        Assert.True(slots.TryTransfer(player, InventorySlotReference.Player(0), InventorySlotReference.Player(1), 1));
        Assert.Equal(2, player.Inventory.Get(1).Count);
        Assert.Equal(1, player.Inventory.TryAddUpTo(StackId.FromBlock(Blocks.ChestForFacing(Blocks.CardinalSouth)), 1));
        Assert.Equal(3, player.Inventory.Get(1).Count);
    }

    [Fact]
    public void A_saved_empty_slot_and_an_old_air_slot_both_read_back_empty()
    {
        var slots = new[] { InventorySlot.Empty, InventorySlot.OfBlock(Blocks.Dirt, 3) };
        var read = new InventorySlot[2];
        Assert.True(SlotBlob.TryUnpack(SlotBlob.Pack(slots), read));
        Assert.True(read[0].IsEmpty);
        Assert.Equal(StackId.FromBlock(Blocks.Dirt), read[1].Id);
    }
}
