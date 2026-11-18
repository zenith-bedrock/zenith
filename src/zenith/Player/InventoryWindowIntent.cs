namespace Zenith.Player;

/// <summary>
/// Inventory / chest window open-close — applied on tick in FIFO order with ISR (ADR §155).
/// Same-session Protocol runs after decide.
/// </summary>
readonly struct InventoryWindowIntent
{
    public enum Kind : byte
    {
        OpenInventory = 1,
        OpenChest = 2,
        Close = 3,
        OpenCraftingTable = 4,
        OpenBrewingStand = 5
    }

    /// <summary>
    /// Real Bedrock clients send this (signed -1) as <c>ContainerClosePacket.WindowId</c> when they
    /// can't identify which window they're closing (documented in PocketMine's
    /// <c>InventoryManager::onClientRemoveWindow</c>). Treated as "close whatever is currently open"
    /// rather than a window id to match exactly — see <c>InventorySystem.ApplyWindow</c>.
    /// </summary>
    public const byte UnknownWindowId = 255;

    public bool HasValue { get; init; }
    public Kind Action { get; init; }
    public int X { get; init; }
    public int Y { get; init; }
    public int Z { get; init; }
    public byte WindowId { get; init; }
    public byte WindowType { get; init; }
    public uint Generation { get; init; }

    public static InventoryWindowIntent OpenInventory() => new()
    {
        HasValue = true,
        Action = Kind.OpenInventory
    };

    public static InventoryWindowIntent OpenChest(int x, int y, int z) => new()
    {
        HasValue = true,
        Action = Kind.OpenChest,
        X = x,
        Y = y,
        Z = z
    };

    public static InventoryWindowIntent OpenCraftingTable(int x, int y, int z) => new()
    {
        HasValue = true,
        Action = Kind.OpenCraftingTable,
        X = x,
        Y = y,
        Z = z
    };

    public static InventoryWindowIntent OpenBrewingStand(int x, int y, int z) => new()
    {
        HasValue = true,
        Action = Kind.OpenBrewingStand,
        X = x,
        Y = y,
        Z = z
    };

    public static InventoryWindowIntent Close(byte windowId, byte windowType) => new()
    {
        HasValue = true,
        Action = Kind.Close,
        WindowId = windowId,
        WindowType = windowType
    };
}
