using Zenith.Player;

namespace Zenith.World;

/// <summary>
/// Server-side state of one placed block that does not fit in its runtime id: what a chest holds, how far a furnace has
/// cooked. Lives inside the <see cref="WorldColumn"/> of its cell, so it is created, persisted, evicted and reloaded with
/// the column — there is no separate store to keep in step (ADR §167).
/// </summary>
abstract class BlockEntity
{
    public abstract BlockEntityType Type { get; }
}

/// <summary>A kind of <see cref="BlockEntity"/>: how to make an empty one and how to turn one into bytes and back.</summary>
sealed class BlockEntityType
{
    private readonly Func<BlockEntity> _create;
    private readonly Func<BlockEntity, byte[]> _encode;
    private readonly Func<ReadOnlyMemory<byte>, BlockEntity?> _decode;

    public BlockEntityType(
        string id,
        Func<BlockEntity> create,
        Func<BlockEntity, byte[]> encode,
        Func<ReadOnlyMemory<byte>, BlockEntity?> decode)
    {
        Id = id;
        _create = create;
        _encode = encode;
        _decode = decode;
    }

    /// <summary>Stable name written to disk; never renumbered.</summary>
    public string Id { get; }

    public BlockEntity Create() => _create();

    public byte[] Encode(BlockEntity entity) => _encode(entity);

    /// <summary>Null when the bytes are not this type's encoding.</summary>
    public BlockEntity? Decode(ReadOnlyMemory<byte> bytes) => _decode(bytes);
}

/// <summary>A block that holds item slots (chest today; barrels, hoppers and furnaces build on it).</summary>
sealed class ContainerEntity : BlockEntity
{
    public const int SlotCount = 27;

    public InventorySlot[] Slots { get; }

    /// <summary>Runtime ids of the players that have this container open; never persisted.</summary>
    public HashSet<long> Openers { get; } = new();

    public ContainerEntity(InventorySlot[]? slots = null)
    {
        Slots = slots ?? CreateEmptySlots();
    }

    public override BlockEntityType Type => BlockEntityTypes.Chest;

    public bool IsEmpty
    {
        get
        {
            foreach (var slot in Slots)
                if (!slot.IsEmpty) return false;
            return true;
        }
    }

    private static InventorySlot[] CreateEmptySlots()
    {
        var slots = new InventorySlot[SlotCount];
        Array.Fill(slots, InventorySlot.Empty);
        return slots;
    }
}

/// <summary>
/// Authoritative block entity for <c>minecraft:brewing_stand</c> (plan 005 phase H):
/// 5 slots (<c>0</c> = reagent, <c>1..3</c> = bottles, <c>4</c> = blaze-powder fuel), brew countdown (<c>400..0</c>),
/// and fuel charges (<c>0..20</c>). Stored in the owning <see cref="WorldColumn"/> via <see cref="BlockEntityStore{T}"/>.
/// </summary>
sealed class BrewingStandEntity : BlockEntity
{
    public const int SlotCount = 5;
    public const int ReagentSlot = 0;
    public const int FirstBottleSlot = 1;
    public const int LastBottleSlot = 3;
    public const int FuelSlot = 4;
    public const short MaxBrewTime = 400;
    public const short MaxFuel = 20;

    public InventorySlot[] Slots { get; }

    /// <summary>Remaining brew ticks (<c>0</c> when idle; counts <c>400</c> down to <c>0</c> while actively brewing).</summary>
    public short BrewTime { get; set; }

    /// <summary>Remaining blaze-powder charges (<c>0..20</c>).</summary>
    public short FuelAmount { get; set; }

    /// <summary>Fuel bar denominator (<c>20</c> once fueled, <c>0</c> before first charge).</summary>
    public short FuelTotal { get; set; }

    /// <summary>Runtime ids of players viewing this stand; never persisted.</summary>
    public HashSet<long> Openers { get; } = new();

    public BrewingStandEntity(InventorySlot[]? slots = null, short brewTime = 0, short fuelAmount = 0, short fuelTotal = 0)
    {
        Slots = slots ?? CreateEmptySlots();
        BrewTime = brewTime;
        FuelAmount = fuelAmount;
        FuelTotal = fuelTotal;
    }

    public override BlockEntityType Type => BlockEntityTypes.BrewingStand;

    public InventorySlot[] CaptureSnapshot()
    {
        var copy = new InventorySlot[SlotCount];
        Array.Copy(Slots, copy, SlotCount);
        return copy;
    }

    public void RestoreSnapshot(InventorySlot[] snapshot) =>
        Array.Copy(snapshot, Slots, SlotCount);

    private static InventorySlot[] CreateEmptySlots()
    {
        var slots = new InventorySlot[SlotCount];
        Array.Fill(slots, InventorySlot.Empty);
        return slots;
    }
}

/// <summary>
/// A furnace, blast furnace or smoker (ADR §188): slot 0 the ingredient, 1 the fuel, 2 the output; how far the current item has cooked,
/// and how long the burning fuel lasts and lasted when lit.
/// </summary>
sealed class FurnaceEntity : BlockEntity
{
    public const int SlotCount = 3;
    public const int IngredientSlot = 0;
    public const int FuelSlot = 1;
    public const int OutputSlot = 2;

    public InventorySlot[] Slots { get; }

    /// <summary>Ticks the current item has cooked.</summary>
    public short CookTime { get; set; }

    /// <summary>Ticks of fuel left (0 = not burning).</summary>
    public short BurnTime { get; set; }

    /// <summary>How long the fuel now burning lasts in total (the client's flame bar).</summary>
    public short BurnDuration { get; set; }

    public FurnaceEntity(InventorySlot[]? slots = null, short cookTime = 0, short burnTime = 0, short burnDuration = 0)
    {
        Slots = slots ?? Enumerable.Repeat(InventorySlot.Empty, SlotCount).ToArray();
        CookTime = cookTime;
        BurnTime = burnTime;
        BurnDuration = burnDuration;
    }

    public override BlockEntityType Type => BlockEntityTypes.Furnace;

    public InventorySlot[] CaptureSnapshot() => (InventorySlot[])Slots.Clone();

    public void RestoreSnapshot(InventorySlot[] snapshot) => Array.Copy(snapshot, Slots, SlotCount);
}

/// <summary>The registry of block entity types; one place knows which blocks carry which.</summary>
static class BlockEntityTypes
{
    public static readonly BlockEntityType Chest = new(
        "chest",
        static () => new ContainerEntity(),
        static entity => SlotBlob.Pack(((ContainerEntity)entity).Slots),
        static bytes =>
        {
            var slots = new InventorySlot[ContainerEntity.SlotCount];
            return SlotBlob.TryUnpack(bytes.Span, slots) ? new ContainerEntity(slots) : null;
        });

    public static readonly BlockEntityType BrewingStand = new(
        "brewing_stand",
        static () => new BrewingStandEntity(),
        static entity =>
        {
            var stand = (BrewingStandEntity)entity;
            var packedSlots = SlotBlob.Pack(stand.Slots);
            var blob = new byte[6 + packedSlots.Length];
            System.Buffers.Binary.BinaryPrimitives.WriteInt16LittleEndian(blob.AsSpan(0, 2), stand.BrewTime);
            System.Buffers.Binary.BinaryPrimitives.WriteInt16LittleEndian(blob.AsSpan(2, 2), stand.FuelAmount);
            System.Buffers.Binary.BinaryPrimitives.WriteInt16LittleEndian(blob.AsSpan(4, 2), stand.FuelTotal);
            packedSlots.CopyTo(blob, 6);
            return blob;
        },
        static bytes =>
        {
            var span = bytes.Span;
            if (span.Length < 6) return null;
            var brewTime = System.Buffers.Binary.BinaryPrimitives.ReadInt16LittleEndian(span[..2]);
            var fuelAmount = System.Buffers.Binary.BinaryPrimitives.ReadInt16LittleEndian(span.Slice(2, 2));
            var fuelTotal = System.Buffers.Binary.BinaryPrimitives.ReadInt16LittleEndian(span.Slice(4, 2));
            if (brewTime < 0 || fuelAmount < 0 || fuelTotal < 0) return null;
            var slots = new InventorySlot[BrewingStandEntity.SlotCount];
            return SlotBlob.TryUnpack(span[6..], slots)
                ? new BrewingStandEntity(slots, brewTime, fuelAmount, fuelTotal)
                : null;
        });

    public static readonly BlockEntityType Furnace = new(
        "furnace",
        static () => new FurnaceEntity(),
        static entity =>
        {
            var furnace = (FurnaceEntity)entity;
            var packedSlots = SlotBlob.Pack(furnace.Slots);
            var blob = new byte[6 + packedSlots.Length];
            System.Buffers.Binary.BinaryPrimitives.WriteInt16LittleEndian(blob.AsSpan(0, 2), furnace.CookTime);
            System.Buffers.Binary.BinaryPrimitives.WriteInt16LittleEndian(blob.AsSpan(2, 2), furnace.BurnTime);
            System.Buffers.Binary.BinaryPrimitives.WriteInt16LittleEndian(blob.AsSpan(4, 2), furnace.BurnDuration);
            packedSlots.CopyTo(blob, 6);
            return blob;
        },
        static bytes =>
        {
            var span = bytes.Span;
            if (span.Length < 6) return null;
            var cook = System.Buffers.Binary.BinaryPrimitives.ReadInt16LittleEndian(span[..2]);
            var burn = System.Buffers.Binary.BinaryPrimitives.ReadInt16LittleEndian(span.Slice(2, 2));
            var duration = System.Buffers.Binary.BinaryPrimitives.ReadInt16LittleEndian(span.Slice(4, 2));
            if (cook < 0 || burn < 0 || duration < 0) return null;
            var slots = new InventorySlot[FurnaceEntity.SlotCount];
            return SlotBlob.TryUnpack(span[6..], slots) ? new FurnaceEntity(slots, cook, burn, duration) : null;
        });

    private static readonly BlockEntityType[] All = [Chest, BrewingStand, Furnace];

    public static bool TryGet(string id, out BlockEntityType type)
    {
        foreach (var candidate in All)
        {
            if (candidate.Id != id) continue;
            type = candidate;
            return true;
        }

        type = null!;
        return false;
    }

    /// <summary>The entity type a placed block needs, or null when its id says everything.</summary>
    public static BlockEntityType? ForBlock(int runtimeId)
    {
        if (Blocks.IsChest(runtimeId)) return Chest;
        if (Blocks.IsBrewingStand(runtimeId)) return BrewingStand;
        return null;
    }
}
