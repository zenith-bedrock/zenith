using Xunit;
using Zenith.Gameplay.Inventory;
using Zenith.Player;
using Zenith.World;

namespace Zenith.Tests;

/// <summary>
/// ADR §189: machines reach containers through faces. A furnace takes its ingredient from the top, fuel from the sides and gives output
/// from the bottom; a brewing stand and a chest follow their vanilla faces; the window's slot rules hold; viewers see the change; a
/// furnace keeps the experience of output a machine took.
/// </summary>
public sealed class MachineTransferTests
{
    private const int X = 2, Y = 64, Z = 2;

    private static StackId Item(string name) => FurnaceRecipes.StackOf(name, ItemPalette.Current);

    private static (IntentTestFixture Fx, FurnaceContainer Furnace, FurnaceEntity Entity) Furnace()
    {
        var fx = new IntentTestFixture();
        Assert.True(Blocks.TryGetDefaultRuntimeId("minecraft:furnace", out var block));
        fx.World.SetBlock(X, Y, Z, block);
        var entity = fx.World.Furnaces.Ensure(X, Y, Z);
        return (fx, new FurnaceContainer(fx.World, X, Y, Z, FurnaceType.Furnace), entity);
    }

    [Fact]
    public void A_furnace_takes_its_ingredient_from_the_top_and_fuel_from_the_sides_and_gives_output_from_the_bottom()
    {
        var (fx, furnace, entity) = Furnace();
        var online = fx.Players.Online;

        Assert.True(MachineTransfer.TryInsert(fx.World, furnace, Face.Up, new InventorySlot(Item("minecraft:raw_iron"), 5), online, out var ore));
        Assert.Equal(5, ore);
        Assert.Equal(new InventorySlot(Item("minecraft:raw_iron"), 5), entity.Slots[FurnaceEntity.IngredientSlot]);

        Assert.True(MachineTransfer.TryInsert(fx.World, furnace, Face.North, new InventorySlot(Item("minecraft:coal"), 2), online, out var coal));
        Assert.Equal(2, coal);
        Assert.False(MachineTransfer.TryInsert(fx.World, furnace, Face.East, new InventorySlot(Item("minecraft:raw_iron"), 1), online, out _)); // not fuel
        Assert.False(MachineTransfer.TryInsert(fx.World, furnace, Face.Down, new InventorySlot(Item("minecraft:coal"), 1), online, out _));

        entity.Slots[FurnaceEntity.OutputSlot] = new InventorySlot(Item("minecraft:iron_ingot"), 3);
        entity.StoredExperience = 2.1f;
        Assert.False(MachineTransfer.TryExtract(fx.World, furnace, Face.West, 1, online, out _));
        Assert.True(MachineTransfer.TryExtract(fx.World, furnace, Face.Down, 1, online, out var taken));
        Assert.Equal(new InventorySlot(Item("minecraft:iron_ingot"), 1), taken);
        Assert.Equal(2, entity.Slots[FurnaceEntity.OutputSlot].Count);
        Assert.Equal(2.1f, entity.StoredExperience);   // a machine is paid nothing; the next player who takes output is
    }

    [Fact]
    public void An_item_fills_matching_stacks_first_and_stops_when_the_slot_is_full()
    {
        var (fx, furnace, entity) = Furnace();
        entity.Slots[FurnaceEntity.IngredientSlot] = new InventorySlot(Item("minecraft:raw_iron"), 60);

        Assert.True(MachineTransfer.TryInsert(fx.World, furnace, Face.Up, new InventorySlot(Item("minecraft:raw_iron"), 10), fx.Players.Online, out var accepted));
        Assert.Equal(4, accepted);
        Assert.Equal(64, entity.Slots[FurnaceEntity.IngredientSlot].Count);
        Assert.False(MachineTransfer.TryInsert(fx.World, furnace, Face.Up, new InventorySlot(Item("minecraft:sand"), 1), fx.Players.Online, out _)); // another item
    }

    [Fact]
    public void A_chest_takes_and_gives_through_any_face_in_slot_order()
    {
        var fx = new IntentTestFixture();
        fx.World.SetBlock(X, Y, Z, Blocks.Chest);
        fx.World.Chests.Ensure(X, Y, Z);
        Assert.True(BlockContainers.TryResolve(fx.World, X, Y, Z, out var chest));
        Assert.True(fx.World.Chests.TrySet(X, Y, Z, 3, new InventorySlot(Item("minecraft:stick"), 60)));

        Assert.True(MachineTransfer.TryInsert(fx.World, chest, Face.South, new InventorySlot(Item("minecraft:stick"), 10), fx.Players.Online, out var accepted));
        Assert.Equal(10, accepted);
        Assert.Equal(64, chest.Get(3).Count);                 // the matching stack first
        Assert.Equal(new InventorySlot(Item("minecraft:stick"), 6), chest.Get(0));   // then the first empty slot

        Assert.True(MachineTransfer.TryExtract(fx.World, chest, Face.Down, 64, fx.Players.Online, out var taken));
        Assert.Equal(new InventorySlot(Item("minecraft:stick"), 6), taken);
        Assert.True(chest.Get(0).IsEmpty);
    }

    [Fact]
    public void A_brewing_stand_takes_blaze_powder_and_bottles_from_the_sides_and_gives_bottles_from_the_bottom()
    {
        var fx = new IntentTestFixture();
        fx.World.SetBlock(X, Y, Z, Blocks.BrewingStand);
        var stand = fx.World.BrewingStands.Ensure(X, Y, Z);
        Assert.True(BlockContainers.TryResolve(fx.World, X, Y, Z, out var container));

        Assert.True(MachineTransfer.TryInsert(fx.World, container, Face.East, new InventorySlot(Item("minecraft:blaze_powder"), 4), fx.Players.Online, out var fuel));
        Assert.Equal(4, fuel);
        Assert.Equal(4, stand.Slots[BrewingStandEntity.FuelSlot].Count);
        Assert.True(MachineTransfer.TryInsert(fx.World, container, Face.West, new InventorySlot(Item("minecraft:glass_bottle"), 5), fx.Players.Online, out var bottles));
        Assert.Equal(3, bottles);                              // one per bottle slot
        Assert.True(MachineTransfer.TryInsert(fx.World, container, Face.Up, new InventorySlot(Item("minecraft:nether_wart"), 2), fx.Players.Online, out _));
        Assert.Equal(Item("minecraft:nether_wart"), stand.Slots[BrewingStandEntity.ReagentSlot].Id);

        Assert.True(MachineTransfer.TryExtract(fx.World, container, Face.Down, 1, fx.Players.Online, out var taken));
        Assert.Equal(Item("minecraft:glass_bottle"), taken.Id);
    }

    [Fact]
    public void A_player_looking_into_the_furnace_sees_what_a_machine_did()
    {
        var (fx, _, _) = Furnace();
        var player = fx.AddInGamePlayer("viewer");
        (player.PositionX, player.PositionY, player.PositionZ) = (X + 0.5f, Y, Z + 2.5f);
        var recorder = new RecordingClientChannel();
        player.AttachClient(recorder);
        Assert.True(player.Windows.SubmitWindowIntent(InventoryWindowIntent.OpenBlock(X, Y, Z, OpenContainerSession.TargetKind.BlockStorage)));
        fx.TickInventory();
        var sent = recorder.Count("SendContainerContent");

        Assert.True(BlockContainers.TryResolve(fx.World, X, Y, Z, out var furnace));
        Assert.True(MachineTransfer.TryInsert(fx.World, furnace, Face.Up, new InventorySlot(Item("minecraft:raw_iron"), 1), fx.Players.Online, out _));

        Assert.Equal(sent + 1, recorder.Count("SendContainerContent"));
    }

    [Fact]
    public void A_crafting_table_is_closed_to_machines()
    {
        var fx = new IntentTestFixture();
        fx.World.SetBlock(X, Y, Z, Blocks.CraftingTable);
        Assert.True(BlockContainers.TryResolve(fx.World, X, Y, Z, out var table));
        Assert.False(MachineTransfer.TryInsert(fx.World, table, Face.Up, new InventorySlot(Item("minecraft:stick"), 1), fx.Players.Online, out _));
        Assert.False(MachineTransfer.TryExtract(fx.World, table, Face.Down, 1, fx.Players.Online, out _));
    }
}
