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
