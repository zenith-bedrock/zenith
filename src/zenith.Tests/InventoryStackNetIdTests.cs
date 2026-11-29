using Zenith.Gameplay.Inventory;
using Zenith.Player;
using Zenith.Protocol;
using Zenith.World;
using Xunit;

namespace Zenith.Tests;

public class InventoryStackNetIdTests
{
    public InventoryStackNetIdTests() => Blocks.EnsureLoaded();

    [Fact]
    public void DescribeForWire_keeps_id_when_rid_and_count_unchanged()
    {
        var fx = new IntentTestFixture();
        var player = fx.AddInGamePlayer("wire");
        Assert.True(player.Inventory.TrySetBlock(0, Blocks.Stone, 8));
        var inv = player.Session.Protocol.Inventory;

        var a = inv.DescribeForWire(InventorySlotReference.Player(0), player.Inventory.Get(0));
        var b = inv.DescribeForWire(InventorySlotReference.Player(0), player.Inventory.Get(0));
        Assert.NotEqual(0, a.StackNetworkId);
        Assert.Equal(a.StackNetworkId, b.StackNetworkId);
    }

    /// <summary>ADR §188: the id follows the stack. Taking some keeps it (the client pipelines on it); another kind of stack gets a new one.</summary>
    [Fact]
    public void DescribeForWire_keeps_the_id_when_only_the_count_changes_and_mints_one_for_another_stack()
    {
        var fx = new IntentTestFixture();
        var player = fx.AddInGamePlayer("follow");
        Assert.True(player.Inventory.TrySetBlock(0, Blocks.Stone, 8));
        var inv = player.Session.Protocol.Inventory;

        var a = inv.DescribeForWire(InventorySlotReference.Player(0), player.Inventory.Get(0));
        Assert.True(player.Inventory.TrySetBlock(0, Blocks.Stone, 7));
        var b = inv.DescribeForWire(InventorySlotReference.Player(0), player.Inventory.Get(0));
        Assert.True(player.Inventory.TrySetBlock(0, Blocks.Dirt, 7));
        var c = inv.DescribeForWire(InventorySlotReference.Player(0), player.Inventory.Get(0));

        Assert.Equal(a.StackNetworkId, b.StackNetworkId);
        Assert.NotEqual(b.StackNetworkId, c.StackNetworkId);
    }

    [Fact]
    public void DescribeForWire_projects_palette_item_that_is_not_a_tool()
    {
        var fx = new IntentTestFixture();
        var player = fx.AddInGamePlayer("bone-wire");
        var bone = fx.Context.ItemPalette.Require("minecraft:bone");
        Assert.True(player.Inventory.TrySetItem(0, bone, 3));

        var wire = player.Session.Protocol.Inventory.DescribeForWire(InventorySlotReference.Player(0), player.Inventory.Get(0));

        Assert.Equal(bone, wire.NetworkId);
        Assert.Equal((ushort)3, wire.Count);
        Assert.Equal(0, wire.BlockRuntimeId);
        Assert.NotEqual(0, wire.StackNetworkId);
    }

    [Fact]
    public void BeginOpenContainerSession_remints_open_container_stack_ids()
    {
        var fx = new IntentTestFixture();
        var player = fx.AddInGamePlayer("new-view");
        var inv = player.Session.Protocol.Inventory;
        var reference = InventorySlotReference.OpenContainer(0);
        var dirt = InventorySlot.OfBlock(Blocks.Dirt, 1);

        inv.BeginOpenContainerSession(1);
        var first = inv.DescribeForWire(reference, dirt);
        inv.BeginOpenContainerSession(2);
        var second = inv.DescribeForWire(reference, dirt);

        Assert.NotEqual(0, first.StackNetworkId);
        Assert.NotEqual(first.StackNetworkId, second.StackNetworkId);
    }

    /// <summary>ADR §188: 0 names an empty slot only, a negative id the request that last changed the slot or the one running.</summary>
    [Fact]
    public void MatchesAdvertised_is_strict_about_zero_and_negative_ids()
    {
        var fx = new IntentTestFixture();
        var player = fx.AddInGamePlayer("strict");
        Assert.True(player.Inventory.TrySetBlock(0, Blocks.Dirt, 4));
        var inv = player.Session.Protocol.Inventory;
        var reference = InventorySlotReference.Player(0);
        _ = inv.DescribeForWire(reference, player.Inventory.Get(0));

        Assert.False(inv.MatchesAdvertisedStackNetId(reference, 0, requestId: -9));
        Assert.False(inv.MatchesAdvertisedStackNetId(reference, -1, requestId: -9));
        Assert.True(inv.MatchesAdvertisedStackNetId(reference, -9, requestId: -9));

        // An answer to request -3 that changed the slot lets the client name it as -3.
        Assert.True(player.Inventory.TrySetBlock(0, Blocks.Dirt, 3));
        _ = inv.DescribeForWire(reference, player.Inventory.Get(0), requestId: -3);
        Assert.True(inv.MatchesAdvertisedStackNetId(reference, -3, requestId: -5));

        Assert.True(player.Inventory.TrySetBlock(0, Blocks.Air, 0));
        _ = inv.DescribeForWire(reference, player.Inventory.Get(0));
        Assert.True(inv.MatchesAdvertisedStackNetId(reference, 0, requestId: -7));
    }

    /// <summary>
    /// ADR §188: a fast client sends its second take before the first's answer arrives, naming the source by the id it knows or by the
    /// first request's id. Both pipelined takes succeed (they used to be refused because the id was reminted on every count change).
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Two_pipelined_takes_from_one_stack_both_succeed(bool secondNamesTheFirstRequest)
    {
        var fx = new IntentTestFixture();
        var player = fx.AddInGamePlayer("fast-clicker");
        player.Inventory.Clear();
        Assert.True(player.Inventory.TrySetBlock(0, Blocks.Stone, 4));
        var inv = player.Session.Protocol.Inventory;
        inv.SendInventoryContent(player.Inventory);
        var advertised = inv.DescribeForWire(InventorySlotReference.Player(0), player.Inventory.Get(0)).StackNetworkId;

        InventoryStackIntent Take(int requestId, int sourceId, int to) => InventoryStackIntent.Create(requestId,
        [
            InventoryStackAction.Transfer(InventorySlotReference.Player(0), InventorySlotReference.Player(to), 1,
                new WireSlot(InventoryContainerMap.Hotbar, 0, sourceId), new WireSlot(InventoryContainerMap.Inventory, (byte)to, 0))
        ]);
        Assert.True(player.Intents.SubmitInventoryStack(Take(-1, advertised, 9)));
        Assert.True(player.Intents.SubmitInventoryStack(Take(-3, secondNamesTheFirstRequest ? -1 : advertised, 10)));
        fx.CreateInventorySystem().Tick(fx.Clock, fx.Players.Online);

        Assert.Equal(2, player.Inventory.Get(0).Count);
        Assert.Equal(1, player.Inventory.Get(9).Count);
        Assert.Equal(1, player.Inventory.Get(10).Count);
    }

    [Fact]
    public void MatchesAdvertised_rejects_wrong_positive_id()
    {
        var fx = new IntentTestFixture();
        var player = fx.AddInGamePlayer("mismatch");
        Assert.True(player.Inventory.TrySetBlock(0, Blocks.Dirt, 1));
        var inv = player.Session.Protocol.Inventory;
        var wire = inv.DescribeForWire(InventorySlotReference.Player(0), player.Inventory.Get(0));
        Assert.True(inv.MatchesAdvertisedStackNetId(InventorySlotReference.Player(0), wire.StackNetworkId, requestId: -1));
        Assert.False(inv.MatchesAdvertisedStackNetId(InventorySlotReference.Player(0), wire.StackNetworkId + 99, requestId: -1));
    }

    [Fact]
    public void InventorySystem_rejects_transfer_on_stack_net_id_mismatch()
    {
        var fx = new IntentTestFixture();
        var player = fx.AddInGamePlayer("isr");
        Assert.True(player.Inventory.TrySetBlock(0, Blocks.Stone, 4));
        Assert.True(player.Inventory.TrySetBlock(9, Blocks.Air, 0));
        var inv = player.Session.Protocol.Inventory;
        inv.SendInventoryContent(player.Inventory);
        var advertised = inv.DescribeForWire(InventorySlotReference.Player(0), player.Inventory.Get(0)).StackNetworkId;

        Assert.True(player.Intents.SubmitInventoryStack(InventoryStackIntent.Create(
            requestId: 7,
            actions:
            [
                InventoryStackAction.Transfer(
                    InventorySlotReference.Player(0), InventorySlotReference.Player(9), 4,
                    new WireSlot(InventoryContainerMap.Hotbar, 0, advertised + 1),
                    new WireSlot(InventoryContainerMap.Inventory, 9, 0))
            ])));

        fx.CreateInventorySystem().Tick(fx.Clock, fx.Players.Online);

        Assert.Equal(4, player.Inventory.Get(0).Count);
        Assert.Equal(Blocks.Stone, player.Inventory.Get(0).Id.Value);
        Assert.True(player.Inventory.Get(9).IsEmpty);
    }

    [Fact]
    public void InventorySystem_accepts_transfer_when_stack_net_id_matches()
    {
        var fx = new IntentTestFixture();
        var player = fx.AddInGamePlayer("ok");
        Assert.True(player.Inventory.TrySetBlock(0, Blocks.Stone, 4));
        Assert.True(player.Inventory.TrySetBlock(9, Blocks.Air, 0));
        var inv = player.Session.Protocol.Inventory;
        inv.SendInventoryContent(player.Inventory);
        var advertised = inv.DescribeForWire(InventorySlotReference.Player(0), player.Inventory.Get(0)).StackNetworkId;

        Assert.True(player.Intents.SubmitInventoryStack(InventoryStackIntent.Create(
            requestId: 8,
            actions:
            [
                InventoryStackAction.Transfer(
                    InventorySlotReference.Player(0), InventorySlotReference.Player(9), 4,
                    new WireSlot(InventoryContainerMap.Hotbar, 0, advertised),
                    new WireSlot(InventoryContainerMap.Inventory, 9, 0))
            ])));

        fx.CreateInventorySystem().Tick(fx.Clock, fx.Players.Online);

        Assert.True(player.Inventory.Get(0).IsEmpty);
        Assert.Equal(4, player.Inventory.Get(9).Count);
        Assert.Equal(Blocks.Stone, player.Inventory.Get(9).Id.Value);
    }
}
