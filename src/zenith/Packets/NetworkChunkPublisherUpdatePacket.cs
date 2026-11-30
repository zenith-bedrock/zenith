using Zenith.Binary;
using Zenith.Packets.Generation;

namespace Zenith.Packets;

/// <summary>
/// Tells the client which area around a block position now has usable chunk data.
/// Without this packet the client ignores terrain even if LevelChunks arrive.
/// PreSpawn sends it before LevelChunks.
/// </summary>
[GamePacket((int)ProtocolInfo.NETWORK_CHUNK_PUBLISHER_UPDATE_PACKET)]
sealed partial class NetworkChunkPublisherUpdatePacket : DataPacket
{
    [WireVar]
    public int BlockX { get; set; }

    [WireVar]
    public int BlockY { get; set; }

    [WireVar]
    public int BlockZ { get; set; }

    [WireVar(unsigned: true)]
    public int Radius { get; set; }

    /// <summary>Chunks the client may keep from its cache; the count is a little-endian uint32, not a varint. Zenith saves none.</summary>
    [WireNestedArray(CountEncoding.FixedUInt, BinaryStream.Endianess.Little)]
    public SavedChunk[] SavedChunks { get; set; } = [];
}

/// <summary>A chunk column position in a publisher update's saved-chunk list.</summary>
readonly record struct SavedChunk(int X, int Z)
{
    public static SavedChunk Read(ref BinaryStream stream) => new(stream.ReadVarInt(), stream.ReadVarInt());

    public void Write(ref BinaryStream writer)
    {
        writer.WriteVarInt(X);
        writer.WriteVarInt(Z);
    }
}
