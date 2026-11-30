using System.Buffers.Binary;
using System.Text;
using Zenith.Player;

namespace Zenith.World;

/// <summary>
/// Packed inventory/chest slot blobs for LevelDB (ADR §39 / §55).
/// v1: version + (i32 value, i32 count) — value assumed Block (migrate-on-read).
/// v2: version + (u8 kind, i32 value, i32 count) per slot.
/// v3 (ADR §147): version + (u8 kind, i32 value, i32 aux, i32 count) per slot; v1/v2 load with aux 0.
/// v4 (ADR §148): version + (u8 kind, i32 value, i32 aux, i32 damage, i32 count) per slot; v1-v3 load with damage 0.
/// v5 (ADR §156): v4 slot header + i32 tag byte length + LE NBT; emitted only when retained tags are present.
/// v6 (ADR §185): an item is saved by its identifier, not its network id: per slot u8 kind, then for a block its i32 network hash and
/// for an item a u16 length and the UTF-8 identifier, then i32 aux, i32 damage, i32 count, i32 tag length and LE NBT. Every write is v6.
/// v1–v5 recorded protocol 2193 item network ids; they are read through <see cref="LegacyItemIds"/> and resolved by name against
/// <see cref="ItemPalette.Current"/>. A legacy item the current palette does not have makes the blob unreadable.
/// </summary>
static class SlotBlob
{
    public const byte Version1 = 1;
    public const byte Version2 = 2;
    public const byte Version3 = 3;
    public const byte Version4 = 4;
    public const byte Version5 = 5;
    public const byte Version6 = 6;
    public const byte Version = Version6;
    private const int SlotBytesV3 = 13;
    private const int SlotBytesV4 = 17;
    private const int MaxIdentifierBytes = 256;

    public static byte[] Pack(ReadOnlySpan<InventorySlot> slots)
    {
        var palette = ItemPalette.Current;
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(Version6);
        foreach (var slot in slots)
        {
            var id = slot.IsEmpty ? StackId.Empty : slot.Id;
            writer.Write((byte)id.Kind);
            if (id.IsItem)
            {
                if (!palette.TryGetName(id.Value, out var name))
                    throw new InvalidOperationException($"Item network id {id.Value} is not in the item palette; it cannot be saved by name.");
                var bytes = Encoding.UTF8.GetBytes(name);
                writer.Write(checked((ushort)bytes.Length));
                writer.Write(bytes);
            }
            else
            {
                writer.Write(id.Value);
            }

            var tag = id.Data.TagBase64 is { } encoded ? Convert.FromBase64String(encoded) : [];
            writer.Write(id.Aux);
            writer.Write(id.Damage);
            writer.Write(slot.IsEmpty ? 0 : slot.Count);
            writer.Write(tag.Length);
            writer.Write(tag);
        }
        return stream.ToArray();
    }

    /// <summary>Marks a slot whose item this build does not know while a v6 blob is read; never a real network id.</summary>
    private const int UnknownItem = int.MinValue;

    public static bool TryUnpack(ReadOnlySpan<byte> data, Span<InventorySlot> destination)
    {
        if (data.Length < 1) return false;
        return data[0] switch
        {
            Version6 => TryUnpackByName(data, destination),
            Version5 => TryUnpackWithTags(data, destination),
            Version4 => TryUnpackAuxLayout(data, destination, hasDamage: true),
            Version3 => TryUnpackAuxLayout(data, destination, hasDamage: false),
            Version2 => TryUnpackV2(data, destination),
            Version1 => TryUnpackV1(data, destination),
            _ => false
        };
    }

    private static bool TryUnpackByName(ReadOnlySpan<byte> data, Span<InventorySlot> destination)
    {
        var palette = ItemPalette.Current;
        var slots = new InventorySlot[destination.Length];
        var offset = 1;
        try
        {
            for (var i = 0; i < slots.Length; i++)
            {
                if (data.Length - offset < 1) return false;
                var kind = data[offset++];
                int value;
                if (kind == (byte)StackKind.Item)
                {
                    if (data.Length - offset < 2) return false;
                    var length = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(offset, 2));
                    offset += 2;
                    if (length is 0 or > MaxIdentifierBytes || data.Length - offset < length) return false;
                    var name = Encoding.UTF8.GetString(data.Slice(offset, length));
                    offset += length;
                    // An item this build does not know empties only its own slot; the stored blob is quarantined by the caller,
                    // which sees that it no longer encodes back the same (ADR §203).
                    value = palette.TryGet(name, out var networkId) ? networkId : UnknownItem;
                }
                else if (kind is (byte)StackKind.Block or 0)
                {
                    // Kind 0 is an empty slot (StackId.Empty, ADR §188); older v6 blobs wrote an empty slot as the air block.
                    if (data.Length - offset < 4) return false;
                    value = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(offset, 4));
                    offset += 4;
                }
                else
                {
                    return false;
                }

                if (data.Length - offset < 16) return false;
                var aux = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(offset, 4));
                var damage = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(offset + 4, 4));
                var count = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(offset + 8, 4));
                var tagLength = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(offset + 12, 4));
                offset += 16;
                if (tagLength < 0 || tagLength > data.Length - offset) return false;
                if (aux is < 0 or > StackId.MaxAux || damage is < 0 or > ItemUserData.MaxDamage ||
                    (kind == (byte)StackKind.Block && (aux != 0 || damage != 0)))
                    return false;
                var tag = tagLength == 0 ? null : Convert.ToBase64String(data.Slice(offset, tagLength));
                offset += tagLength;
                if (value == UnknownItem)
                {
                    slots[i] = InventorySlot.Empty;
                    continue;
                }
                var id = StackId.Of((StackKind)kind, value, aux, new ItemUserData(damage, tag));
                slots[i] = count <= 0 || id.IsEmpty ? InventorySlot.Empty : new InventorySlot(id, count);
            }
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidDataException or Zenith.Nbt.NbtException or DecoderFallbackException)
        {
            return false;
        }
        if (offset != data.Length) return false;
        slots.CopyTo(destination);
        return true;
    }

    /// <summary>A protocol 2193 item network id (v1–v5) resolved to the current palette by name (ADR §185).</summary>
    private static bool TryMigrateItem(int legacyNetworkId, out int networkId)
    {
        networkId = 0;
        if (!LegacyItemIds.TryGetName(legacyNetworkId, out var name) || !ItemPalette.Current.TryGet(name, out var current))
            return false;
        networkId = current;
        return true;
    }

    private static bool TryUnpackWithTags(ReadOnlySpan<byte> data, Span<InventorySlot> destination)
    {
        var slots = new InventorySlot[destination.Length];
        var offset = 1;
        try
        {
            for (var i = 0; i < slots.Length; i++)
            {
                if (data.Length - offset < SlotBytesV4 + 4) return false;
                var header = data.Slice(offset, SlotBytesV4 + 4);
                var kind = header[0];
                var value = BinaryPrimitives.ReadInt32LittleEndian(header.Slice(1, 4));
                var aux = BinaryPrimitives.ReadInt32LittleEndian(header.Slice(5, 4));
                var damage = BinaryPrimitives.ReadInt32LittleEndian(header.Slice(9, 4));
                var count = BinaryPrimitives.ReadInt32LittleEndian(header.Slice(13, 4));
                var tagLength = BinaryPrimitives.ReadInt32LittleEndian(header.Slice(17, 4));
                offset += SlotBytesV4 + 4;
                if (kind is not ((byte)StackKind.Block or (byte)StackKind.Item) ||
                    tagLength < 0 || tagLength > data.Length - offset) return false;
                var tag = tagLength == 0 ? null : Convert.ToBase64String(data.Slice(offset, tagLength));
                offset += tagLength;
                var empty = count <= 0 || (kind == (byte)StackKind.Block && value == Blocks.Air);
                if (!empty && kind == (byte)StackKind.Item && !TryMigrateItem(value, out value)) empty = true; // unknown in this build: the slot stays empty (ADR §203)
                var id = StackId.Of((StackKind)kind, value, aux, new ItemUserData(damage, tag));
                slots[i] = empty || id.IsEmpty ? InventorySlot.Empty : new InventorySlot(id, count);
            }
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidDataException or Zenith.Nbt.NbtException)
        {
            return false;
        }
        if (offset != data.Length) return false;
        slots.CopyTo(destination);
        return true;
    }

    /// <summary>v3 and v4 differ only by the damage field, so they share one reader.</summary>
    private static bool TryUnpackAuxLayout(ReadOnlySpan<byte> data, Span<InventorySlot> destination, bool hasDamage)
    {
        var slotBytes = hasDamage ? SlotBytesV4 : SlotBytesV3;
        if (data.Length < 1 + destination.Length * slotBytes) return false;

        var slots = new InventorySlot[destination.Length];
        for (var i = 0; i < slots.Length; i++)
        {
            var o = 1 + i * slotBytes;
            var kindByte = data[o];
            if (kindByte is not ((byte)StackKind.Block or (byte)StackKind.Item))
                return false;
            var value = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(o + 1, 4));
            var aux = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(o + 5, 4));
            var damage = hasDamage ? BinaryPrimitives.ReadInt32LittleEndian(data.Slice(o + 9, 4)) : 0;
            var count = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(o + slotBytes - 4, 4));
            var isBlock = (StackKind)kindByte == StackKind.Block;
            if (aux is < 0 or > StackId.MaxAux || damage is < 0 or > ItemUserData.MaxDamage || (isBlock && (aux != 0 || damage != 0)))
                return false;
            var empty = count <= 0 || (isBlock && value == Blocks.Air);
            if (!empty && !isBlock && !TryMigrateItem(value, out value)) empty = true; // unknown in this build: the slot stays empty (ADR §203)
            var id = StackId.Of((StackKind)kindByte, value, aux, new ItemUserData(damage));
            slots[i] = empty || id.IsEmpty ? InventorySlot.Empty : new InventorySlot(id, count);
        }

        slots.CopyTo(destination);
        return true;
    }

    private static bool TryUnpackV2(ReadOnlySpan<byte> data, Span<InventorySlot> destination)
    {
        var need = 1 + destination.Length * 9;
        if (data.Length < need) return false;

        var slots = new InventorySlot[destination.Length];
        for (var i = 0; i < slots.Length; i++)
        {
            var o = 1 + i * 9;
            var kindByte = data[o];
            if (kindByte is not ((byte)StackKind.Block or (byte)StackKind.Item))
                return false;
            var value = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(o + 1, 4));
            var count = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(o + 5, 4));
            var isBlock = (StackKind)kindByte == StackKind.Block;
            var empty = count <= 0 || (isBlock && value == Blocks.Air);
            if (!empty && !isBlock && !TryMigrateItem(value, out value)) empty = true; // unknown in this build: the slot stays empty (ADR §203)
            var id = StackId.Of((StackKind)kindByte, value);
            slots[i] = empty || id.IsEmpty ? InventorySlot.Empty : new InventorySlot(id, count);
        }

        slots.CopyTo(destination);
        return true;
    }

    /// <summary>
    /// v1 migrate-on-read: a value that was a 2193 tool network id is an item (resolved by name), anything else a block (ADR §55, §185).
    /// </summary>
    private static bool TryUnpackV1(ReadOnlySpan<byte> data, Span<InventorySlot> destination)
    {
        var need = 1 + destination.Length * 8;
        if (data.Length < need) return false;

        for (var i = 0; i < destination.Length; i++)
        {
            var o = 1 + i * 8;
            var value = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(o, 4));
            var count = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(o + 4, 4));
            if (count <= 0 || value == Blocks.Air || value == 0)
            {
                destination[i] = InventorySlot.Empty;
                continue;
            }

            var id = TryMigrateItem(value, out var item) && Tools.IsTool(item)
                ? StackId.FromItem(item)
                : StackId.FromBlock(value);
            destination[i] = new InventorySlot(id, count);
        }

        return true;
    }
}
