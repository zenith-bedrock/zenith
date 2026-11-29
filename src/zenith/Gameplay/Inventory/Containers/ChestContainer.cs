using Zenith.Gameplay.Policy;
using Zenith.Gameplay.Ports;
using Zenith.Gameplay.Replication;
using Zenith.Gameplay.WorldInteraction;
using Zenith.Player;
using Zenith.World;

namespace Zenith.Gameplay.Inventory;

/// <summary>A single chest or both halves of a double chest (ADR §56, §188): 27 or 54 slots that take anything.</summary>
sealed class ChestContainer(World.World world, (int X, int Y, int Z) cell, OpenChestView view) : IBlockContainer, IItemPort
{
    // A chest takes and gives through every face, slot by slot from the first (both halves of a double chest, in window order).
    private static readonly int[] Single = [.. Enumerable.Range(0, 27)];
    private static readonly int[] Double = [.. Enumerable.Range(0, 54)];

    private ReadOnlySpan<int> AllSlots => SlotCount == Double.Length ? Double : Single.AsSpan(0, Math.Min(SlotCount, Single.Length));

    public ReadOnlySpan<int> InsertSlots(Face from, InventorySlot item) => AllSlots;

    public ReadOnlySpan<int> ExtractSlots(Face to) => AllSlots;

    public OpenChestView View { get; } = view;

    public ContainerKind Kind => ContainerKind.Chest;
    public byte WindowType => InventoryContainerMap.WindowTypeChest;
    public (int X, int Y, int Z) Cell { get; } = cell;
    public int SlotCount => View.SlotCount;

    public bool Covers(int x, int y, int z) => View.Contains(x, y, z);

    public bool SharesStorageWith(IBlockContainer other) =>
        other is ChestContainer chest && (chest.Covers(View.PrimaryX, View.PrimaryY, View.PrimaryZ) ||
            (View.TryGetPartner(out var x, out var y, out var z) && chest.Covers(x, y, z)));

    public InventorySlot Get(int index) => world.Chests.GetOpen(View, index);

    public bool TrySet(int index, InventorySlot value) => world.Chests.TrySetOpen(View, index, value);

    public bool Accepts(int index, InventorySlot value, ItemPalette palette) => (uint)index < (uint)SlotCount;

    public int Capacity(int index, StackId id) => ItemStackLimits.For(id);

    public bool IsTakeOnly(int index) => false;

    public InventorySlot[] Capture() => world.Chests.CaptureOpenSnapshot(View);

    public void Restore(InventorySlot[] snapshot) => world.Chests.RestoreOpenSnapshot(View, snapshot);

    public bool TryFromWire(byte containerId, byte wireSlot, out int index)
    {
        index = wireSlot;
        return containerId == InventoryContainerMap.Chest && wireSlot < SlotCount;
    }

    public bool TryToWire(int index, out byte containerId, out byte wireSlot)
    {
        containerId = InventoryContainerMap.Chest;
        wireSlot = (byte)index;
        return (uint)index < (uint)SlotCount;
    }

    public bool IsStillThere(World.World w) =>
        Blocks.IsChest(w.GetBlock(View.PrimaryX, View.PrimaryY, View.PrimaryZ)) &&
        (!View.TryGetPartner(out var x, out var y, out var z) || Blocks.IsChest(w.GetBlock(x, y, z)));

    public bool InReach(Player.Player player) =>
        BlockEditSystem.IsWithinReach(player, View.PrimaryX, View.PrimaryY, View.PrimaryZ) ||
        (View.TryGetPartner(out var x, out var y, out var z) && BlockEditSystem.IsWithinReach(player, x, y, z));

    public PolicyDecision CheckAccess(ContainerAccessGuard access, Player.Player player, ContainerAccessKind kind) =>
        access.Check(player, View, kind);

    public void Prepare(World.World w)
    {
        w.Chests.Ensure(View.PrimaryX, View.PrimaryY, View.PrimaryZ);
        if (View.TryGetPartner(out var x, out var y, out var z)) w.Chests.Ensure(x, y, z);
    }

    public void AddViewer(Player.Player player, IReadOnlyList<Player.Player> online)
    {
        if (world.Chests.TryAddOpener(View.PrimaryX, View.PrimaryY, View.PrimaryZ, player.RuntimeId))
            ChestLidFanout.Open(online, player.Client, View.PrimaryX, View.PrimaryY, View.PrimaryZ);
        if (View.TryGetPartner(out var x, out var y, out var z) && world.Chests.TryAddOpener(x, y, z, player.RuntimeId))
            ChestLidFanout.Open(online, player.Client, x, y, z);
    }

    public void RemoveViewer(Player.Player player, IReadOnlyList<Player.Player> online)
    {
        if (world.Chests.TryRemoveOpener(View.PrimaryX, View.PrimaryY, View.PrimaryZ, player.RuntimeId))
            ChestLidFanout.Close(online, player.Client, View.PrimaryX, View.PrimaryY, View.PrimaryZ);
        if (View.TryGetPartner(out var x, out var y, out var z) && world.Chests.TryRemoveOpener(x, y, z, player.RuntimeId))
            ChestLidFanout.Close(online, player.Client, x, y, z);
    }

    public void SendOpen(IInventoryChannel channel, byte windowId) =>
        channel.SendBlockContainerOpen(windowId, WindowType, Cell.X, Cell.Y, Cell.Z);

    public void SendContent(IInventoryChannel channel, byte windowId) => channel.SendContainerContent(windowId, Capture());

    public void Changed(World.World w, IReadOnlyList<Player.Player> online)
    {
        w.MarkBlockEntityDirty(View.PrimaryX, View.PrimaryZ);
        if (View.TryGetPartner(out var x, out _, out var z)) w.MarkBlockEntityDirty(x, z);
    }

    public int ReleaseExperience(InventorySlot[]? before, Random random) => 0;

    public IReadOnlyList<InventorySlot> BrokenContents() =>
        world.Chests.TryGetSlots(Cell.X, Cell.Y, Cell.Z, out var slots) ? slots : [];

    /// <summary>Only the broken half goes; its partner is a single chest again, and its tile tells the clients so.</summary>
    public void Remove(World.World w, IReadOnlyList<Player.Player> online, IClientChannel? breaker)
    {
        if (w.Chests.ClearOpeners(Cell.X, Cell.Y, Cell.Z) && breaker is not null)
            ChestLidFanout.Close(online, breaker, Cell.X, Cell.Y, Cell.Z);
        _ = w.Chests.RemoveAndDump(Cell.X, Cell.Y, Cell.Z);
        if (View.TryGetOther(Cell.X, Cell.Y, Cell.Z, out var x, out var y, out var z))
            ChestActorFanout.Publish(online, w, x, y, z);
    }
}
