using System.Buffers.Binary;

namespace Zenith.World;

/// <summary>What a stored record is. The value is the first byte of the key, so records of one kind sit together.</summary>
enum RecordKind : byte
{
    /// <summary>One <see cref="ColumnCodec"/> blob per chunk column (ADR §167).</summary>
    Column = 1,
    Inventory = 2,
    Armor = 3,
    Offhand = 4,
    PlayerData = 5,

    /// <summary>
    /// The first format of the world's generator identity: an int32 seed and the terrain mode. Read only to migrate a world that has
    /// no <see cref="WorldIdentity"/> record yet, and then left in place (ADR §300).
    /// </summary>
    WorldMetadata = 0x10,

    /// <summary>The world's game rules in <see cref="GameRuleCodec"/> bytes. One per world.</summary>
    GameRules = 0x11,

    /// <summary>
    /// Opaque state a server module keeps with the world (for example protected regions), one record per module, keyed by
    /// <see cref="RecordKey.Module"/>. The world stores the bytes and never reads them.
    /// </summary>
    ModuleState = 0x12,

    /// <summary>The world's generator identity: int64 seed, generator version and terrain mode (ADR §300). One per world.</summary>
    WorldIdentity = 0x13,

    /// <summary>A record kept aside because it could not be read in full (ADR §203).</summary>
    Quarantine = 0x20,
}

/// <summary>
/// Typed address of a stored record (ADR §168). The on-disk key is binary: the kind byte, then the payload. Column
/// coordinates are big-endian with the sign bit flipped, so byte order equals numeric order and columns that are
/// neighbours in the world are neighbours in the key space. A column of a dimension other than the overworld appends the
/// dimension id after x and z, the shape of BDS's chunk key (ADR §300); <see cref="Dimension"/> is 0 for every other kind.
/// </summary>
readonly record struct RecordKey(RecordKind Kind, long A = 0, long B = 0, int Dimension = 0)
{
    private const int ColumnLength = 1 + 2 * sizeof(int);
    private const int DimensionColumnLength = ColumnLength + sizeof(int);
    private const int PlayerLength = 1 + 16;
    private const int ModuleLength = 1 + sizeof(long);

    /// <summary>
    /// The column at <paramref name="coord"/> in <paramref name="dimension"/> (a <c>DimensionId</c>: 0 overworld, 1 Nether, 2 End). The
    /// overworld's key is the 9-byte key every earlier Zenith world already has, so no stored column moves (ADR §300).
    /// </summary>
    public static RecordKey Column(ChunkCoord coord, int dimension = 0)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(dimension);
        return new RecordKey(RecordKind.Column, coord.X, coord.Z, dimension);
    }

    public static RecordKey Player(RecordKind kind, Guid uuid)
    {
        Span<byte> bytes = stackalloc byte[16];
        uuid.TryWriteBytes(bytes, bigEndian: true, out _);
        return new RecordKey(kind, BinaryPrimitives.ReadInt64BigEndian(bytes), BinaryPrimitives.ReadInt64BigEndian(bytes[8..]));
    }

    public static RecordKey Singleton(RecordKind kind) => new(kind);

    /// <summary>
    /// The record of one module. The name is hashed (FNV-1a, 64 bit) into the key, so the world needs no list of modules; the
    /// hash is part of the on-disk format, which is why it is spelled out here rather than taken from a runtime hash code.
    /// </summary>
    public static RecordKey Module(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var hash = 14695981039346656037UL;
        foreach (var b in System.Text.Encoding.UTF8.GetBytes(name))
            hash = (hash ^ b) * 1099511628211UL;
        return new RecordKey(RecordKind.ModuleState, unchecked((long)hash));
    }

    /// <summary>Where <paramref name="original"/> is kept when it cannot be read in full: the FNV-1a 64 hash of its encoded key.</summary>
    public static RecordKey Quarantine(RecordKey original)
    {
        var hash = 14695981039346656037UL;
        foreach (var b in original.ToBytes())
            hash = (hash ^ b) * 1099511628211UL;
        return new RecordKey(RecordKind.Quarantine, unchecked((long)hash));
    }

    public int EncodedLength => Kind switch
    {
        RecordKind.Column => Dimension == 0 ? ColumnLength : DimensionColumnLength,
        RecordKind.Inventory or RecordKind.Armor or RecordKind.Offhand or RecordKind.PlayerData => PlayerLength,
        RecordKind.ModuleState or RecordKind.Quarantine => ModuleLength,
        _ => 1,
    };

    /// <summary>Writes the key into <paramref name="destination"/> (at least <see cref="EncodedLength"/> bytes).</summary>
    public void WriteTo(Span<byte> destination)
    {
        destination[0] = (byte)Kind;
        switch (Kind)
        {
            case RecordKind.Column:
                BinaryPrimitives.WriteUInt32BigEndian(destination[1..], (uint)(int)A ^ 0x8000_0000u);
                BinaryPrimitives.WriteUInt32BigEndian(destination[5..], (uint)(int)B ^ 0x8000_0000u);
                if (Dimension != 0) BinaryPrimitives.WriteUInt32BigEndian(destination[ColumnLength..], (uint)Dimension);
                break;
            case RecordKind.Inventory or RecordKind.Armor or RecordKind.Offhand or RecordKind.PlayerData:
                BinaryPrimitives.WriteInt64BigEndian(destination[1..], A);
                BinaryPrimitives.WriteInt64BigEndian(destination[9..], B);
                break;
            case RecordKind.ModuleState or RecordKind.Quarantine:
                BinaryPrimitives.WriteInt64BigEndian(destination[1..], A);
                break;
        }
    }

    public byte[] ToBytes()
    {
        var bytes = new byte[EncodedLength];
        WriteTo(bytes);
        return bytes;
    }
}
