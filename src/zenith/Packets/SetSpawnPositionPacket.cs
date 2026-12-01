using Zenith.Binary;

namespace Zenith.Packets;

/// <summary>
/// Tells the client where the player's (or world's) spawn point is, for the compass and the respawn screen. BDS writes
/// <see cref="Unset"/> (INT_MIN) for a position that does not exist: a player spawn point no bed or anchor set, and the causing block
/// when nothing caused the spawn (capture 024, ADR §209).
/// </summary>
class SetSpawnPositionPacket : DataPacket, IEncodable
{
    public override int Id => (int)ProtocolInfo.SET_SPAWN_POSITION_PACKET;

    public const int TYPE_PLAYER_SPAWN = 0;
    public const int TYPE_WORLD_SPAWN = 1;

    /// <summary>BDS's sentinel for "no position".</summary>
    public const int Unset = int.MinValue;

    public int SpawnType { get; set; } = TYPE_PLAYER_SPAWN;
    public int X { get; set; }
    public int Y { get; set; }
    public int Z { get; set; }
    public int Dimension { get; set; } = DimensionId.Overworld;

    /// <summary>The bed or respawn anchor that set the spawn point; <see cref="Unset"/> when none did.</summary>
    public int CausingX { get; set; } = Unset;
    public int CausingY { get; set; } = Unset;
    public int CausingZ { get; set; } = Unset;

    /// <summary>What BDS sends at join for a player with no spawn point of their own (capture 024).</summary>
    public static SetSpawnPositionPacket NoPlayerSpawnPoint() => new()
    {
        SpawnType = TYPE_PLAYER_SPAWN,
        X = Unset,
        Y = Unset,
        Z = Unset,
        Dimension = DimensionId.Undefined
    };

    public Span<byte> Encode()
    {
        var writer = new BinaryStream();
        writer.WriteUnsignedVarInt(Id);
        writer.WriteVarInt(SpawnType);
        writer.WriteVarInt(X);
        writer.WriteVarInt(Y);
        writer.WriteVarInt(Z);
        writer.WriteVarInt(Dimension);
        writer.WriteVarInt(CausingX);
        writer.WriteVarInt(CausingY);
        writer.WriteVarInt(CausingZ);
        return writer.GetBufferDisposing();
    }
}
