using System.Buffers.Binary;

namespace Zenith.World;

/// <summary>
/// Keeps the stored bytes of a record the server could not read in full (ADR §203): a column with a block this build does not know,
/// an inventory with an unknown item, a player record that fails its checks. They are copied, with the record's key, under a
/// quarantine key before anything can overwrite the original, so a later build or an upgrade tool can recover them. The first copy of
/// a record is kept; a later one never replaces it.
/// </summary>
static class RecordQuarantine
{
    /// <summary>Copies <paramref name="blob"/> aside unless this record is already quarantined. Returns whether a copy was made.</summary>
    public static bool Keep(IChunkStorage storage, RecordKey original, byte[] blob)
    {
        var key = RecordKey.Quarantine(original);
        if (storage.GetAsync(key).AsTask().GetAwaiter().GetResult() is not null) return false;
        storage.PutAsync(key, Pack(original, blob)).AsTask().GetAwaiter().GetResult();
        return true;
    }

    /// <summary>The stored form: the original key's length (u16 LE) and bytes, then the original blob.</summary>
    public static byte[] Pack(RecordKey original, byte[] blob)
    {
        var key = original.ToBytes();
        var packed = new byte[2 + key.Length + blob.Length];
        BinaryPrimitives.WriteUInt16LittleEndian(packed, (ushort)key.Length);
        key.CopyTo(packed, 2);
        blob.CopyTo(packed, 2 + key.Length);
        return packed;
    }

    /// <summary>Reads a quarantined record back: the original key's bytes and the original blob.</summary>
    public static bool TryUnpack(byte[] packed, out byte[] originalKey, out byte[] blob)
    {
        originalKey = blob = [];
        if (packed.Length < 2) return false;
        var keyLength = BinaryPrimitives.ReadUInt16LittleEndian(packed);
        if (packed.Length < 2 + keyLength) return false;
        originalKey = packed[2..(2 + keyLength)];
        blob = packed[(2 + keyLength)..];
        return true;
    }
}
