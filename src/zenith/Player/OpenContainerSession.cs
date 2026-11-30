using Zenith.Gameplay.Inventory;
using Zenith.Gameplay.Ports;
using Zenith.World;

namespace Zenith.Player;

/// <summary>
/// Authoritative per-player view of the one Bedrock window currently open for that connection (ADR §188): its window id (allocated per
/// open), the window it shows, its generation, what kind of window it is, and the block container behind it. It owns lifecycle only, never
/// inventory transaction rules.
/// </summary>
readonly record struct OpenContainerSession(
    byte WindowId,
    WindowKind Window,
    uint Generation,
    OpenContainerSession.TargetKind Target,
    IBlockContainer? Container)
{
    /// <summary>What a window is, as far as the slot areas a request may name are concerned.</summary>
    public enum TargetKind : byte
    {
        /// <summary>The player's own inventory (and its 2×2 grid).</summary>
        PlayerInventory = 1,

        /// <summary>A block container with slots of its own (chest, brewing stand): requests address them as the open container.</summary>
        BlockStorage = 2,

        /// <summary>A crafting table: its 3×3 grid is the player's own (ADR §139).</summary>
        CraftingTable = 3,
    }

    public static OpenContainerSession PlayerInventory(byte windowId, uint generation) =>
        new(windowId, WindowKind.Inventory, generation, TargetKind.PlayerInventory, null);

    public static OpenContainerSession Block(byte windowId, uint generation, IBlockContainer container) =>
        new(windowId, container.Window, generation, TargetOf(container), container);

    public static TargetKind TargetOf(IBlockContainer container) =>
        container.Kind == ContainerKind.CraftingTable ? TargetKind.CraftingTable : TargetKind.BlockStorage;

    /// <summary>The chest (or double chest) behind the window; null for any other window.</summary>
    public OpenChestView? Chest => Container is ChestContainer chest ? chest.View : null;
}
