using Zenith.Gameplay.Policy;
using Zenith.Gameplay.Ports;
using Zenith.Gameplay.WorldInteraction;
using Zenith.Player;
using Zenith.World;

namespace Zenith.Gameplay.Inventory;

/// <summary>
/// A brewing stand (plan 005 phase H, ADR §188): slot 0 the reagent, 1 to 3 one bottle each, 4 blaze powder. Its wire splits them over
/// three container ids (input, result, fuel); its window data is the brew progress and the fuel bar.
/// </summary>
sealed class BrewingStandContainer(World.World world, int x, int y, int z) : IBlockContainer, IItemPort
{
    public ReadOnlySpan<int> InsertSlots(Face from, InventorySlot item) =>
        ItemPortFaces.BrewingInsert(from, item.Id.IsItem && ItemPalette.Current.TryGetName(item.Id.Value, out var name) && name == ItemNames.BlazePowder);

    public ReadOnlySpan<int> ExtractSlots(Face to) => ItemPortFaces.BrewingExtract(to);

    public const int PropertyBrewTime = 0;
    public const int PropertyFuelAmount = 1;
    public const int PropertyFuelTotal = 2;

    public ContainerKind Kind => ContainerKind.BrewingStand;
    public byte WindowType => InventoryContainerMap.WindowTypeBrewingStand;
    public (int X, int Y, int Z) Cell { get; } = (x, y, z);
    public int SlotCount => BrewingStandEntity.SlotCount;

    private BrewingStandEntity? Entity => world.BrewingStands.TryGet(x, y, z, out var stand) ? stand : null;

    public bool Covers(int cx, int cy, int cz) => (cx, cy, cz) == Cell;

    public bool SharesStorageWith(IBlockContainer other) => other is BrewingStandContainer stand && stand.Cell == Cell;

    public InventorySlot Get(int index) =>
        (uint)index < BrewingStandEntity.SlotCount && Entity is { } stand ? stand.Slots[index] : InventorySlot.Empty;

    public bool TrySet(int index, InventorySlot value)
    {
        if ((uint)index >= BrewingStandEntity.SlotCount || Entity is not { } stand) return false;
        stand.Slots[index] = value.IsEmpty ? InventorySlot.Empty : value;
        return true;
    }

    public bool Accepts(int index, InventorySlot value, ItemPalette palette)
    {
        if ((uint)index >= BrewingStandEntity.SlotCount) return false;
        if (value.IsEmpty || index == BrewingStandEntity.ReagentSlot) return true;
        if (!value.Id.IsItem || !palette.TryGetName(value.Id.Value, out var name)) return false;
        if (index == BrewingStandEntity.FuelSlot) return name == ItemNames.BlazePowder;
        return value.Count <= 1 && (Survival.PotionItems.IsBottleItemName(name) || name == ItemNames.GlassBottle);
    }

    public int Capacity(int index, StackId id) => IsBottleSlot(index) ? 1 : ItemStackLimits.For(id);

    public bool IsTakeOnly(int index) => false;

    private static bool IsBottleSlot(int index) => index is >= BrewingStandEntity.FirstBottleSlot and <= BrewingStandEntity.LastBottleSlot;

    public InventorySlot[] Capture() => Entity?.CaptureSnapshot() ?? [];

    public void Restore(InventorySlot[] snapshot)
    {
        if (Entity is { } stand && snapshot.Length == BrewingStandEntity.SlotCount) stand.RestoreSnapshot(snapshot);
    }

    public bool TryFromWire(byte containerId, byte wireSlot, out int index)
    {
        index = wireSlot;
        return containerId switch
        {
            InventoryContainerMap.BrewingStandInput => wireSlot == BrewingStandEntity.ReagentSlot,
            InventoryContainerMap.BrewingStandResult => IsBottleSlot(wireSlot),
            InventoryContainerMap.BrewingStandFuel => wireSlot == BrewingStandEntity.FuelSlot,
            _ => false,
        };
    }

    public bool TryToWire(int index, out byte containerId, out byte wireSlot)
    {
        wireSlot = (byte)index;
        containerId = index switch
        {
            BrewingStandEntity.ReagentSlot => InventoryContainerMap.BrewingStandInput,
            BrewingStandEntity.FuelSlot => InventoryContainerMap.BrewingStandFuel,
            _ => InventoryContainerMap.BrewingStandResult,
        };
        return (uint)index < BrewingStandEntity.SlotCount;
    }

    public bool IsStillThere(World.World w) => Blocks.IsBrewingStand(w.GetBlock(x, y, z));

    public bool InReach(Player.Player player) => BlockEditSystem.IsWithinReach(player, x, y, z);

    public PolicyDecision CheckAccess(ContainerAccessGuard access, Player.Player player, ContainerAccessKind kind) =>
        access.Check(player, x, y, z, kind);

    public void Prepare(World.World w) => _ = w.BrewingStands.Ensure(x, y, z);

    public void AddViewer(Player.Player player, IReadOnlyList<Player.Player> online) => Entity?.Openers.Add(player.RuntimeId);

    public void RemoveViewer(Player.Player player, IReadOnlyList<Player.Player> online) => Entity?.Openers.Remove(player.RuntimeId);

    public void SendOpen(IInventoryChannel channel, byte windowId) => channel.SendBlockContainerOpen(windowId, WindowType, x, y, z);

    public void SendContent(IInventoryChannel channel, byte windowId)
    {
        if (Entity is not { } stand) return;
        channel.SendContainerContent(windowId, stand.CaptureSnapshot());
        SendData(channel, windowId, stand);
    }

    public static void SendData(IInventoryChannel channel, byte windowId, BrewingStandEntity stand)
    {
        channel.SendContainerData(windowId, PropertyBrewTime, stand.BrewTime);
        channel.SendContainerData(windowId, PropertyFuelAmount, stand.FuelAmount);
        channel.SendContainerData(windowId, PropertyFuelTotal, stand.FuelTotal);
    }

    public void Changed(World.World w, IReadOnlyList<Player.Player> online)
    {
        if (Entity is not { } stand) return;
        w.MarkBlockEntityDirty(x, z);
        BrewingStandBottleSync.Sync(w, x, y, z, stand, online);
    }

    public IReadOnlyList<InventorySlot> BrokenContents() => Capture();

    public int ReleaseExperience(InventorySlot[]? before, Random random) => 0;

    public void Remove(World.World w, IReadOnlyList<Player.Player> online, IClientChannel? breaker) =>
        _ = w.BrewingStands.TryRemove(x, y, z, out _);
}
