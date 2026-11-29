using Zenith.Gameplay.Policy;
using Zenith.Gameplay.Ports;
using Zenith.Gameplay.WorldInteraction;
using Zenith.Player;
using Zenith.World;

namespace Zenith.Gameplay.Inventory;

/// <summary>
/// A crafting table (ADR §139, §188): it stores nothing. Its 3×3 grid is the opening player's own (<see cref="PlayerTableCraftUi"/>);
/// what the contract gives it is the open and close lifecycle, the reach and block checks, and closing its users when it breaks.
/// </summary>
sealed class CraftingTableContainer(int x, int y, int z) : IBlockContainer
{
    public ContainerKind Kind => ContainerKind.CraftingTable;
    public byte WindowType => InventoryContainerMap.WindowTypeWorkbench;
    public (int X, int Y, int Z) Cell { get; } = (x, y, z);
    public int SlotCount => 0;

    public bool Covers(int cx, int cy, int cz) => (cx, cy, cz) == Cell;

    // Each player's grid is their own: nothing is shared between two players at one table.
    public bool SharesStorageWith(IBlockContainer other) => false;

    public InventorySlot Get(int index) => InventorySlot.Empty;
    public bool TrySet(int index, InventorySlot value) => false;
    public bool Accepts(int index, InventorySlot value, ItemPalette palette) => false;
    public int Capacity(int index, StackId id) => 0;
    public bool IsTakeOnly(int index) => false;
    public InventorySlot[] Capture() => [];
    public void Restore(InventorySlot[] snapshot) { }

    public bool TryFromWire(byte containerId, byte wireSlot, out int index)
    {
        index = -1;
        return false;
    }

    public bool TryToWire(int index, out byte containerId, out byte wireSlot)
    {
        containerId = wireSlot = 0;
        return false;
    }

    public bool IsStillThere(World.World world) => Blocks.IsCraftingTable(world.GetBlock(x, y, z));
    public bool InReach(Player.Player player) => BlockEditSystem.IsWithinReach(player, x, y, z);

    // Using a table moves nothing out of a shared store, so no container policy is asked.
    public PolicyDecision CheckAccess(ContainerAccessGuard access, Player.Player player, ContainerAccessKind kind) => PolicyDecision.Allow;

    public void Prepare(World.World world) { }
    public void AddViewer(Player.Player player, IReadOnlyList<Player.Player> online) { }
    public void RemoveViewer(Player.Player player, IReadOnlyList<Player.Player> online) { }

    public void SendOpen(IInventoryChannel channel, byte windowId) => channel.SendBlockContainerOpen(windowId, WindowType, x, y, z);

    public void SendContent(IInventoryChannel channel, byte windowId) { }
    public void Changed(World.World world, IReadOnlyList<Player.Player> online) { }
    public IReadOnlyList<InventorySlot> BrokenContents() => [];

    public int ReleaseExperience(InventorySlot[]? before, Random random) => 0;
    public void Remove(World.World world, IReadOnlyList<Player.Player> online, IClientChannel? breaker) { }
}
