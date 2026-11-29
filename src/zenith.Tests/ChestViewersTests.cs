using Xunit;
using Zenith.Gameplay.WorldInteraction;
using Zenith.Player;
using Zenith.World;

namespace Zenith.Tests;

/// <summary>
/// ADR §184: two players looking into one chest, the chest broken while it is open, and items conserved across the chest, both
/// players and the floor when both act on it in the same tick. Built on the runtime the server composes.
/// </summary>
public sealed class ChestViewersTests
{
    private const int X = 2, Y = 64, Z = 2;

    private static (IntentTestFixture Fx, Player.Player A, Player.Player B, RecordingClientChannel ARec, RecordingClientChannel BRec)
        TwoViewers(GameMode mode = GameMode.Survival)
    {
        var fx = new IntentTestFixture();
        fx.World.SetBlock(X, Y, Z, Blocks.Chest);
        var a = fx.AddInGamePlayer("viewer-a", mode);
        var b = fx.AddInGamePlayer("viewer-b", mode);
        var aRec = new RecordingClientChannel();
        var bRec = new RecordingClientChannel();
        foreach (var (player, recorder, dz) in new[] { (a, aRec, 2.5f), (b, bRec, -1.5f) })
        {
            player.Inventory.Clear();
            player.PositionX = X + 0.5f;
            player.PositionY = Y;
            player.PositionZ = Z + dz;
            player.AttachClient(recorder);
            Assert.True(player.Windows.SubmitWindowIntent(InventoryWindowIntent.OpenChest(X, Y, Z)));
        }

        fx.TickInventory();
        Assert.NotNull(a.Windows.OpenChest);
        Assert.NotNull(b.Windows.OpenChest);
        return (fx, a, b, aRec, bRec);
    }

    private static void FillChest(IntentTestFixture fx, int count)
    {
        Assert.True(fx.World.Chests.TryGetSlots(X, Y, Z, out var slots));
        slots[0] = InventorySlot.OfBlock(Blocks.Dirt, count);
    }

    private static InventoryStackIntent FromChest(Player.Player player, int requestId, int count, int toSlot) =>
        InventoryStackIntent.Create(
            requestId,
            [InventoryStackAction.Transfer(InventorySlotReference.OpenContainer(0), InventorySlotReference.Player(toSlot), count)],
            player.Windows.OpenContainer!.Value.Generation,
            requiresOpenContainer: true,
            OpenContainerSession.TargetKind.BlockStorage);

    private static int DirtIn(Player.Player player)
    {
        var total = 0;
        for (var slot = 0; slot < PlayerInventory.FullInventorySize; slot++)
        {
            var stack = player.Inventory.Get(slot);
            if (!stack.IsEmpty && stack.Id == StackId.FromBlock(Blocks.Dirt)) total += stack.Count;
        }
        return total;
    }

    [Fact]
    public void A_change_by_one_viewer_reaches_the_other_viewer()
    {
        var (fx, a, _, _, bRec) = TwoViewers();
        FillChest(fx, 5);
        bRec.Calls.Clear();

        Assert.True(a.Intents.SubmitInventoryStack(FromChest(a, 1, 5, toSlot: 9)));
        fx.TickInventory();

        Assert.Equal(5, DirtIn(a));
        Assert.True(bRec.Count("SendContainerContent") >= 1, "the other viewer must be sent the chest's new content");
    }

    [Fact]
    public void Breaking_an_open_chest_closes_every_viewers_window()
    {
        var (fx, a, b, aRec, bRec) = TwoViewers(GameMode.Creative);

        Assert.True(a.Intents.SubmitBlockEdit(BlockEditIntent.Set(X, Y, Z, Blocks.Air)));
        new BlockEditSystem(fx.Players, fx.World, fx.Context.Durability, fx.Context.BlockPolicies, fx.Context.EventBus)
            .Tick(fx.Clock, fx.Players.Online);

        Assert.Equal(Blocks.Air, fx.World.GetBlock(X, Y, Z));
        foreach (var (player, recorder) in new[] { (a, aRec), (b, bRec) })
        {
            Assert.Null(player.Windows.OpenChest);
            Assert.Equal(1, recorder.Count("SendContainerClose"));
            Assert.Equal(1, recorder.Count("EndOpenContainerSession"));
        }
    }

    [Fact]
    public void Two_viewers_taking_and_dropping_in_one_tick_conserve_every_item()
    {
        var (fx, a, b, _, _) = TwoViewers();
        FillChest(fx, 10);

        Assert.True(a.Intents.SubmitInventoryStack(FromChest(a, 1, 4, toSlot: 9)));
        Assert.True(b.Intents.SubmitInventoryStack(FromChest(b, 1, 3, toSlot: 9)));
        Assert.True(b.Intents.SubmitInventoryStack(InventoryStackIntent.Create(2, [InventoryStackAction.Drop(InventorySlotReference.Player(9), 2)])));
        fx.TickInventory();

        Assert.True(fx.World.Chests.TryGetSlots(X, Y, Z, out var slots));
        var inChest = slots.Where(s => !s.IsEmpty && s.Id == StackId.FromBlock(Blocks.Dirt)).Sum(s => s.Count);
        var onFloor = fx.World.FloorDrops.Snapshot().Where(d => d.Id == StackId.FromBlock(Blocks.Dirt)).Sum(d => d.Count);

        Assert.Equal(4, DirtIn(a));
        Assert.Equal(1, DirtIn(b));
        Assert.Equal(2, onFloor);
        Assert.Equal(10, inChest + DirtIn(a) + DirtIn(b) + onFloor);
    }
}
