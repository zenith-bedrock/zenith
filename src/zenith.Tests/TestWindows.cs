using Zenith.Gameplay.Inventory;
using Zenith.Player;
using Zenith.World;

namespace Zenith.Tests;

/// <summary>Opens a block window directly, for tests that do not go through a window intent (ADR §188).</summary>
internal static class TestWindows
{
    public static OpenContainerSession OpenChestForTest(this Player.Player player, byte windowId, byte windowType, OpenChestView view) =>
        player.Windows.OpenBlock(new ChestContainer(player.Level, view.Primary, view), windowId);

    public static OpenContainerSession OpenCraftingTableForTest(this Player.Player player, byte windowId, byte windowType) =>
        player.Windows.OpenBlock(new CraftingTableContainer(0, 0, 0), windowId);
}

/// <summary>Wire slots as a client names them: with the stack id this session last advertised for the slot (ADR §188).</summary>
internal static class TestWires
{
    public static WireSlot AdvertisedWire(this Player.Player player, byte container, byte slot)
    {
        if (!InventoryContainerMap.TryMap(container, slot, out var reference)) return new WireSlot(container, slot);
        var stack = InventorySlotResolver.GetSlot(player, player.Level, reference);
        return new WireSlot(container, slot, player.Session.Protocol.Inventory.DescribeForWire(reference, stack).StackNetworkId);
    }
}
