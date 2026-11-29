using Zenith.Gameplay.Policy;
using Zenith.Gameplay.Ports;
using Zenith.Gameplay.WorldInteraction;
using Zenith.Player;
using Zenith.World;

namespace Zenith.Gameplay.Inventory;

/// <summary>
/// A furnace, blast furnace or smoker window (ADR §188): slot 0 the ingredient (wire container per kind), 1 the fuel (fuel only),
/// 2 the output (take-only). Its window data is the cook progress and the flame.
/// </summary>
sealed class FurnaceContainer(World.World world, int x, int y, int z, FurnaceType type) : IBlockContainer, IItemPort
{
    public ReadOnlySpan<int> InsertSlots(Face from, InventorySlot item) => ItemPortFaces.FurnaceInsert(from);

    public ReadOnlySpan<int> ExtractSlots(Face to) => ItemPortFaces.FurnaceExtract(to);

    public const int PropertyCookTime = 0;
    public const int PropertyBurnTime = 1;
    public const int PropertyBurnDuration = 2;

    public FurnaceType Type { get; } = type;
    public ContainerKind Kind => ContainerKind.Furnace;
    public byte WindowType => Type.WindowType;
    public (int X, int Y, int Z) Cell { get; } = (x, y, z);
    public int SlotCount => FurnaceEntity.SlotCount;

    private FurnaceEntity? Entity => world.Furnaces.TryGet(x, y, z, out var furnace) ? furnace : null;

    public bool Covers(int cx, int cy, int cz) => (cx, cy, cz) == Cell;

    public bool SharesStorageWith(IBlockContainer other) => other is FurnaceContainer furnace && furnace.Cell == Cell;

    public InventorySlot Get(int index) =>
        (uint)index < FurnaceEntity.SlotCount && Entity is { } furnace ? furnace.Slots[index] : InventorySlot.Empty;

    public bool TrySet(int index, InventorySlot value)
    {
        if ((uint)index >= FurnaceEntity.SlotCount || Entity is not { } furnace) return false;
        furnace.Slots[index] = value.IsEmpty ? InventorySlot.Empty : value;
        return true;
    }

    public bool Accepts(int index, InventorySlot value, ItemPalette palette) => index switch
    {
        _ when value.IsEmpty => true,
        FurnaceEntity.IngredientSlot => true,
        FurnaceEntity.FuelSlot => FurnaceFuels.Current.TicksOf(value.Id) > 0 || IsBucket(value.Id, palette),
        _ => false
    };

    // An empty bucket may sit in the fuel slot: it is what a burnt lava bucket leaves there.
    private static bool IsBucket(StackId id, ItemPalette palette) =>
        FurnaceRecipes.TryNameOf(id, palette, out var name) && name == ItemNames.Bucket;

    public int Capacity(int index, StackId id) => ItemStackLimits.For(id);

    public bool IsTakeOnly(int index) => index == FurnaceEntity.OutputSlot;

    public InventorySlot[] Capture() => Entity?.CaptureSnapshot() ?? [];

    public void Restore(InventorySlot[] snapshot)
    {
        if (Entity is { } furnace && snapshot.Length == FurnaceEntity.SlotCount) furnace.RestoreSnapshot(snapshot);
    }

    public bool TryFromWire(byte containerId, byte wireSlot, out int index)
    {
        index = wireSlot;
        return (containerId == Type.IngredientWire && wireSlot == FurnaceEntity.IngredientSlot) ||
               (containerId == FurnaceType.FuelWire && wireSlot == FurnaceEntity.FuelSlot) ||
               (containerId == FurnaceType.OutputWire && wireSlot == FurnaceEntity.OutputSlot);
    }

    public bool TryToWire(int index, out byte containerId, out byte wireSlot)
    {
        wireSlot = (byte)index;
        containerId = index switch
        {
            FurnaceEntity.IngredientSlot => Type.IngredientWire,
            FurnaceEntity.FuelSlot => FurnaceType.FuelWire,
            _ => FurnaceType.OutputWire,
        };
        return (uint)index < FurnaceEntity.SlotCount;
    }

    public bool IsStillThere(World.World w) => FurnaceType.TryOf(w.GetBlock(x, y, z), out var now, out _) && now == Type;

    public bool InReach(Player.Player player) => BlockEditSystem.IsWithinReach(player, x, y, z);

    public PolicyDecision CheckAccess(ContainerAccessGuard access, Player.Player player, ContainerAccessKind kind) =>
        access.Check(player, x, y, z, kind);

    public void Prepare(World.World w) => _ = w.Furnaces.Ensure(x, y, z);

    public void AddViewer(Player.Player player, IReadOnlyList<Player.Player> online) { }

    public void RemoveViewer(Player.Player player, IReadOnlyList<Player.Player> online) { }

    public void SendOpen(IInventoryChannel channel, byte windowId) => channel.SendBlockContainerOpen(windowId, WindowType, x, y, z);

    public void SendContent(IInventoryChannel channel, byte windowId)
    {
        if (Entity is not { } furnace) return;
        channel.SendContainerContent(windowId, furnace.CaptureSnapshot());
        SendData(channel, windowId, furnace);
    }

    public static void SendData(IInventoryChannel channel, byte windowId, FurnaceEntity furnace)
    {
        channel.SendContainerData(windowId, PropertyCookTime, furnace.CookTime);
        channel.SendContainerData(windowId, PropertyBurnTime, furnace.BurnTime);
        channel.SendContainerData(windowId, PropertyBurnDuration, furnace.BurnDuration);
    }

    public void Changed(World.World w, IReadOnlyList<Player.Player> online) => w.MarkBlockEntityDirty(x, z);

    public IReadOnlyList<InventorySlot> BrokenContents() => Capture();

    /// <summary>
    /// Taking output pays the experience stored for it, in proportion to what was taken; what stays in the output keeps its share.
    /// Breaking the furnace pays all of it (minecraft.wiki, Smelting; Dragonfly pays it on taking too).
    /// </summary>
    public int ReleaseExperience(InventorySlot[]? before, Random random)
    {
        if (Entity is not { } furnace || furnace.StoredExperience <= 0) return 0;
        float share;
        if (before is null) share = furnace.StoredExperience;
        else
        {
            if (before.Length != FurnaceEntity.SlotCount) return 0;
            var had = before[FurnaceEntity.OutputSlot].IsEmpty ? 0 : before[FurnaceEntity.OutputSlot].Count;
            var output = furnace.Slots[FurnaceEntity.OutputSlot];
            var left = output.IsEmpty ? 0 : output.Count;
            if (had <= left) return 0;
            share = left == 0 ? furnace.StoredExperience : furnace.StoredExperience * (had - left) / had;
        }
        furnace.StoredExperience = share >= furnace.StoredExperience ? 0 : furnace.StoredExperience - share;
        var points = (int)MathF.Floor(share);
        if (random.NextSingle() < share - points) points++;
        return points;
    }

    public void Remove(World.World w, IReadOnlyList<Player.Player> online, IClientChannel? breaker) =>
        _ = w.Furnaces.TryRemove(x, y, z, out _);
}
