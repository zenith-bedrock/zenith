using Xunit;
using Zenith.Gameplay.Inventory;
using Zenith.Gameplay.WorldInteraction;
using Zenith.Player;
using Zenith.World;

namespace Zenith.Tests;

/// <summary>
/// ADR §188: every block container goes through one contract. The behaviours that used to differ per container — a crafting table
/// broken under its user, window ids, the result slot, a wire id from another container — hold for all of them.
/// </summary>
public sealed class ContainerContractTests
{
    private const int X = 2, Y = 64, Z = 2;

    private static (IntentTestFixture Fx, Player.Player Player, RecordingClientChannel Recorder) Viewer(int block, InventoryWindowIntent open,
        GameMode mode = GameMode.Survival, string name = "user")
    {
        var fx = new IntentTestFixture();
        fx.World.SetBlock(X, Y, Z, block);
        var (player, recorder) = Join(fx, name, mode, 2.5f);
        Assert.True(player.Windows.SubmitWindowIntent(open));
        fx.TickInventory();
        Assert.NotNull(player.Windows.OpenBlockContainer);
        return (fx, player, recorder);
    }

    private static (Player.Player, RecordingClientChannel) Join(IntentTestFixture fx, string name, GameMode mode, float dz)
    {
        var player = fx.AddInGamePlayer(name, mode);
        var recorder = new RecordingClientChannel();
        player.Inventory.Clear();
        player.PositionX = X + 0.5f;
        player.PositionY = Y;
        player.PositionZ = Z + dz;
        player.AttachClient(recorder);
        return (player, recorder);
    }

    private static void Break(IntentTestFixture fx, Player.Player breaker)
    {
        Assert.True(breaker.Intents.SubmitBlockEdit(BlockEditIntent.Set(X, Y, Z, Blocks.Air)));
        new BlockEditSystem(fx.Players, fx.World, fx.Context.Durability, fx.Context.BlockPolicies, fx.Context.EventBus)
            .Tick(fx.Clock, fx.Players.Online);
        Assert.Equal(Blocks.Air, fx.World.GetBlock(X, Y, Z));
    }

    [Fact]
    public void Breaking_a_crafting_table_closes_its_users_window()
    {
        var (fx, player, recorder) = Viewer(Blocks.CraftingTable, InventoryWindowIntent.OpenCraftingTable(X, Y, Z), GameMode.Creative);
        Assert.True(player.Windows.IsAtCraftingTable);

        Break(fx, player);

        // Before, the table's window stayed open and 3×3 crafting kept working with no table.
        Assert.False(player.Windows.IsAtCraftingTable);
        Assert.Null(player.Windows.OpenContainer);
        Assert.Equal(1, recorder.Count("SendContainerClose"));
    }

    [Fact]
    public void Breaking_a_brewing_stand_closes_every_viewers_window()
    {
        var (fx, a, aRec) = Viewer(Blocks.BrewingStand, InventoryWindowIntent.OpenBrewingStand(X, Y, Z), GameMode.Creative, "a");
        var (b, bRec) = Join(fx, "b", GameMode.Creative, -1.5f);
        Assert.True(b.Windows.SubmitWindowIntent(InventoryWindowIntent.OpenBrewingStand(X, Y, Z)));
        fx.TickInventory();
        Assert.NotNull(b.Windows.OpenBrewingStand);

        Break(fx, a);

        Assert.Null(a.Windows.OpenContainer);
        Assert.Null(b.Windows.OpenContainer);
        Assert.Equal(1, aRec.Count("SendContainerClose"));
        Assert.Equal(1, bRec.Count("SendContainerClose"));
    }

    [Fact]
    public void A_change_in_a_brewing_stand_reaches_the_other_viewer()
    {
        var (fx, a, _) = Viewer(Blocks.BrewingStand, InventoryWindowIntent.OpenBrewingStand(X, Y, Z), name: "a");
        var (b, bRec) = Join(fx, "b", GameMode.Survival, -1.5f);
        Assert.True(b.Windows.SubmitWindowIntent(InventoryWindowIntent.OpenBrewingStand(X, Y, Z)));
        fx.TickInventory();
        Assert.True(a.Inventory.TrySetItem(0, fx.Context.ItemPalette.Require(ItemNames.BlazePowder), 1));
        bRec.Calls.Clear();

        var session = a.Windows.OpenContainer!.Value;
        Assert.True(a.Intents.SubmitInventoryStack(InventoryStackIntent.Create(1,
            [InventoryStackAction.Transfer(InventorySlotReference.Player(0), InventorySlotReference.OpenContainer(BrewingStandEntity.FuelSlot), 1)],
            session.Generation, requiresOpenContainer: true, OpenContainerSession.TargetKind.BlockStorage)));
        fx.TickInventory();

        Assert.True(fx.World.BrewingStands.TryGet(X, Y, Z, out var stand));
        Assert.False(stand.Slots[BrewingStandEntity.FuelSlot].IsEmpty);
        Assert.True(bRec.Count("SendContainerContent") >= 1, "the other viewer must be sent the stand's new content");
    }

    [Fact]
    public void Each_open_gets_its_own_window_id()
    {
        var (fx, player, _) = Viewer(Blocks.Chest, InventoryWindowIntent.OpenChest(X, Y, Z));
        var first = player.Windows.OpenContainer!.Value.WindowId;
        Assert.True(player.Windows.SubmitWindowIntent(InventoryWindowIntent.Close(first, InventoryContainerMap.WindowTypeChest)));
        Assert.True(player.Windows.SubmitWindowIntent(InventoryWindowIntent.OpenChest(X, Y, Z)));
        fx.TickInventory();

        var second = player.Windows.OpenContainer!.Value.WindowId;
        Assert.InRange(first, 1, PlayerWindows.MaxWindowId);
        Assert.InRange(second, 1, PlayerWindows.MaxWindowId);
        Assert.NotEqual(first, second);
    }

    [Fact]
    public void Nothing_can_be_placed_into_the_craft_result()
    {
        var fx = new IntentTestFixture();
        var player = fx.AddInGamePlayer("placer");
        player.Inventory.Clear();
        Assert.True(player.Inventory.TrySetBlock(0, Blocks.Dirt, 4));
        var slots = new InventorySlots(fx.World, new ContainerAccessGuard(null));

        Assert.False(slots.TryTransfer(player, InventorySlotReference.Player(0), InventorySlotReference.CraftResult, 1));
        Assert.False(slots.TrySwap(player, InventorySlotReference.Player(0), InventorySlotReference.CraftResult));
        Assert.Equal(4, player.Inventory.Get(0).Count);
    }

    [Fact]
    public void A_request_naming_another_containers_wire_id_is_refused()
    {
        var (fx, player, _) = Viewer(Blocks.Chest, InventoryWindowIntent.OpenChest(X, Y, Z));
        Assert.True(fx.World.Chests.TryGetSlots(X, Y, Z, out var slots));
        slots[BrewingStandEntity.FuelSlot] = InventorySlot.OfBlock(Blocks.Dirt, 3);

        // The chest's slot 4 named as a brewing stand's fuel slot (wire container 11).
        var session = player.Windows.OpenContainer!.Value;
        Assert.True(player.Intents.SubmitInventoryStack(InventoryStackIntent.Create(1,
            [InventoryStackAction.Transfer(InventorySlotReference.OpenContainer(BrewingStandEntity.FuelSlot), InventorySlotReference.Player(0), 3,
                new WireSlot(InventoryContainerMap.BrewingStandFuel, BrewingStandEntity.FuelSlot), new WireSlot(InventoryContainerMap.Hotbar, 0))],
            session.Generation, requiresOpenContainer: true, OpenContainerSession.TargetKind.BlockStorage)));
        fx.TickInventory();

        Assert.Equal(3, slots[BrewingStandEntity.FuelSlot].Count);
        Assert.True(player.Inventory.Get(0).IsEmpty);
    }

    [Fact]
    public void An_open_whose_block_is_no_longer_that_container_is_refused()
    {
        var fx = new IntentTestFixture();
        fx.World.SetBlock(X, Y, Z, Blocks.Chest);
        var (player, _) = Join(fx, "late", GameMode.Survival, 2.5f);
        Assert.True(player.Windows.SubmitWindowIntent(InventoryWindowIntent.OpenCraftingTable(X, Y, Z)));
        fx.TickInventory();

        // A chest clicked as a crafting table (the block changed between the click and the tick) opens nothing.
        Assert.Null(player.Windows.OpenContainer);
    }
}
