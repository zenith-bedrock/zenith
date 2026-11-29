namespace Zenith.Player;

/// <summary>
/// Inventory / block window open-close — applied on tick in FIFO order with ISR (ADR §155). Opening a block window names its cell and
/// what kind of window it will be; the tick resolves the container there and re-checks it (ADR §188).
/// </summary>
readonly struct InventoryWindowIntent
{
    public enum Kind : byte
    {
        OpenInventory = 1,
        OpenBlock = 2,
        Close = 3
    }

    /// <summary>
    /// Real Bedrock clients send this (signed -1) as <c>ContainerClosePacket.WindowId</c> when they
    /// can't identify which window they're closing (documented in PocketMine's
    /// <c>InventoryManager::onClientRemoveWindow</c>). Treated as "close whatever is currently open"
    /// rather than a window id to match exactly — see <c>ContainerSessions.Apply</c>.
    /// </summary>
    public const byte UnknownWindowId = 255;

    public bool HasValue { get; init; }
    public Kind Action { get; init; }
    public int X { get; init; }
    public int Y { get; init; }
    public int Z { get; init; }

    /// <summary>For a close, the window the client closes; for an open, the id reserved for it when it was queued.</summary>
    public byte WindowId { get; init; }
    public byte WindowType { get; init; }
    public uint Generation { get; init; }

    /// <summary>For <see cref="Kind.OpenBlock"/>: what the window will be, from the block when it was clicked.</summary>
    public OpenContainerSession.TargetKind Target { get; init; }

    public static InventoryWindowIntent OpenInventory() => new()
    {
        HasValue = true,
        Action = Kind.OpenInventory
    };

    public static InventoryWindowIntent OpenBlock(int x, int y, int z, OpenContainerSession.TargetKind target) => new()
    {
        HasValue = true,
        Action = Kind.OpenBlock,
        X = x,
        Y = y,
        Z = z,
        Target = target
    };

    public static InventoryWindowIntent OpenChest(int x, int y, int z) => OpenBlock(x, y, z, OpenContainerSession.TargetKind.BlockStorage);

    public static InventoryWindowIntent OpenBrewingStand(int x, int y, int z) => OpenBlock(x, y, z, OpenContainerSession.TargetKind.BlockStorage);

    public static InventoryWindowIntent OpenCraftingTable(int x, int y, int z) => OpenBlock(x, y, z, OpenContainerSession.TargetKind.CraftingTable);

    public static InventoryWindowIntent Close(byte windowId, byte windowType) => new()
    {
        HasValue = true,
        Action = Kind.Close,
        WindowId = windowId,
        WindowType = windowType
    };
}
