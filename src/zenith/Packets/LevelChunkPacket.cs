using Zenith.Binary;
using Zenith.Packets.Generation;

namespace Zenith.Packets;

/// <summary>
/// Carries one 16x16 chunk column's terrain data to the client.
/// Payload vem de <see cref="World.ChunkPayloads"/> (flat base + biomes); edits via UpdateBlock/overlay.
/// Layout from Falcon's <c>LevelChunkPacket.cpp</c> (protocol 2225, with the client biome update flag).
/// </summary>
[GamePacket((int)ProtocolInfo.LEVEL_CHUNK_PACKET)]
sealed partial class LevelChunkPacket : DataPacket
{
    [WireVar]
    public int ChunkX { get; set; }

    [WireVar]
    public int ChunkZ { get; set; }

    [WireVar]
    public int DimensionId { get; set; } = global::Zenith.Packets.DimensionId.Overworld;

    [WireVar(unsigned: true)]
    public int SubChunkCount { get; set; }

    /// <summary>Client request sub-chunk limit (an optional varint, ADR §79); Zenith sends none.</summary>
    [WireOptional]
    [WireVar]
    public int? SubChunkRequestLimit { get; set; }

    /// <summary>Client-side chunk cache (blob hashing); not supported yet.</summary>
    [Wire]
    public bool CacheEnabled { get; set; }

    /// <summary>Blob ids for the cache; the list is always present since 2168, empty with the cache off.</summary>
    [WireNestedArray]
    public ChunkBlobId[] BlobIds { get; set; } = [];

    [WireByteArray]
    public byte[] ExtraPayload { get; set; } = Array.Empty<byte>();

    /// <summary>Is Client Biome Update (2225): server biomes do not override the client's.</summary>
    [Wire]
    public bool ClientBiomeUpdate { get; set; }
}

/// <summary>A chunk-cache blob id: a little-endian uint64 hash.</summary>
readonly record struct ChunkBlobId(ulong Hash)
{
    public static ChunkBlobId Read(ref BinaryStream stream) => new(stream.ReadULong(BinaryStream.Endianess.Little));

    public void Write(ref BinaryStream writer) => writer.WriteULong(Hash, BinaryStream.Endianess.Little);
}
