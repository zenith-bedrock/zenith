using Zenith.Gameplay.Policy;
using Zenith.Gameplay.Ports;
using Zenith.Player;
using Zenith.World;

namespace Zenith.Gameplay.Inventory;

/// <summary>What sits behind an open block window (ADR §188).</summary>
enum ContainerKind : byte
{
    Chest = 1,
    CraftingTable = 2,
    BrewingStand = 3,
    Furnace = 4
}

/// <summary>
/// A container a player can have open on a block (ADR §188): its slots and their rules, its wire mapping, what its client is sent, and
/// what happens to its viewers and contents. <see cref="ContainerSessions"/>, <see cref="StackRequestApplier"/>, the slot resolver and
/// <c>BlockEditSystem</c> only talk to this; adding a container is one implementation and one line in <see cref="BlockContainers"/>.
/// One instance describes one open window; it reads the block entity each time, so a stale instance never holds items.
/// </summary>
interface IBlockContainer
{
    ContainerKind Kind { get; }

    /// <summary>The window it shows (ADR §196); the inventory protocol maps it to Bedrock's window type.</summary>
    WindowKind Window { get; }

    /// <summary>The cell the player opened.</summary>
    (int X, int Y, int Z) Cell { get; }

    /// <summary>Whether <paramref name="x"/>, <paramref name="y"/>, <paramref name="z"/> is one of the cells this container spans (both halves of a double chest).</summary>
    bool Covers(int x, int y, int z);

    /// <summary>Whether <paramref name="other"/> shows the same storage, so a change in one is a change in the other.</summary>
    bool SharesStorageWith(IBlockContainer other);

    int SlotCount { get; }

    InventorySlot Get(int index);

    /// <summary>Raw write of a slot the caller has validated; false when the storage is gone.</summary>
    bool TrySet(int index, InventorySlot value);

    /// <summary>Whether <paramref name="value"/> may be put in slot <paramref name="index"/> by a player (an empty value always may).</summary>
    bool Accepts(int index, InventorySlot value, ItemPalette palette);

    /// <summary>How many of <paramref name="id"/> slot <paramref name="index"/> holds.</summary>
    int Capacity(int index, StackId id);

    /// <summary>A slot a player can take from but never put into (a result).</summary>
    bool IsTakeOnly(int index);

    InventorySlot[] Capture();

    void Restore(InventorySlot[] snapshot);

    bool TryFromWire(byte containerId, byte wireSlot, out int index);

    bool TryToWire(int index, out byte containerId, out byte wireSlot);

    /// <summary>Whether the block is still this container (a double chest: both halves still chests).</summary>
    bool IsStillThere(World.World world);

    bool InReach(Player.Player player);

    PolicyDecision CheckAccess(ContainerAccessGuard access, Player.Player player, ContainerAccessKind kind);

    /// <summary>Makes sure the block entity exists before the first open.</summary>
    void Prepare(World.World world);

    /// <summary>The player now views it (a chest's lid opens for the first viewer).</summary>
    void AddViewer(Player.Player player, IReadOnlyList<Player.Player> online);

    /// <summary>The player no longer views it (a chest's lid closes after the last viewer).</summary>
    void RemoveViewer(Player.Player player, IReadOnlyList<Player.Player> online);

    void SendOpen(IInventoryChannel channel, byte windowId);

    /// <summary>The slots, and any window data (a brewing stand's progress).</summary>
    void SendContent(IInventoryChannel channel, byte windowId);

    /// <summary>After a committed change of its slots: persist and update the block (a brewing stand shows its bottles).</summary>
    void Changed(World.World world, IReadOnlyList<Player.Player> online);

    /// <summary>What falls out when the block at <see cref="Cell"/> breaks (the broken half of a double chest only).</summary>
    IReadOnlyList<InventorySlot> BrokenContents();

    /// <summary>
    /// Experience points a player earns from this container, paid out now: by a request that turned <paramref name="before"/> into the
    /// current slots (a furnace pays its stored smelting experience for the share of the output taken), or, with <paramref name="before"/>
    /// null, by breaking the block (all of it). A fraction left over is a chance of one more point. 0 for a container that keeps none.
    /// </summary>
    int ReleaseExperience(InventorySlot[]? before, Random random);

    /// <summary>The block was broken: what was inside (already planned as floor drops), then the storage goes.</summary>
    void Remove(World.World world, IReadOnlyList<Player.Player> online, IClientChannel? breaker);
}
