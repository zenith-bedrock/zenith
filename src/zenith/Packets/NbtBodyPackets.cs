using Zenith.Binary;
using Zenith.Nbt;

namespace Zenith.Packets;

/// <summary>
/// A packet whose whole body is one network-NBT compound (ADR §185): the vanilla data it carries is modelled as an NBT tree, decoded
/// from what BDS sent and encoded back to the same bytes.
/// </summary>
abstract class NbtBodyPacket : DataPacket, IEncodable, IDecodable
{
    public NbtCompound Body { get; set; } = new();

    public Span<byte> Encode()
    {
        var writer = new BinaryStream();
        writer.WriteUnsignedVarInt(Id);
        writer.Write(NbtCodec.Encode(new NbtNamedTag("", NbtTag.Compound(Body)), NbtEncoding.Network));
        return writer.GetBufferDisposing();
    }

    public void Decode(ref BinaryStream stream)
    {
        var rest = stream.Buffer.AsSpan(stream.Offset, stream.Length - stream.Offset);
        var decoded = NbtCodec.Decode(rest, NbtEncoding.Network);
        if (!decoded.Root.Tag.TryGetCompound(out var body))
            throw new InvalidDataException($"{GetType().Name} body is not an NBT compound.");
        Body = body;
        stream.Offset += decoded.BytesConsumed;
    }
}

/// <summary>AvailableActorIdentifiers (0x77): every actor identifier the client may be told about, as BDS lists them.</summary>
sealed class AvailableActorIdentifiersPacket : NbtBodyPacket
{
    public override int Id => (int)ProtocolInfo.AVAILABLE_ENTITY_IDENTIFIERS_PACKET;
}

/// <summary>SyncActorProperty (0xa5): one actor type's data-driven property definitions; BDS sends one per actor type that has any.</summary>
sealed class SyncActorPropertyPacket : NbtBodyPacket
{
    public override int Id => (int)ProtocolInfo.SYNC_ENTITY_PROPERTY_PACKET;
}
