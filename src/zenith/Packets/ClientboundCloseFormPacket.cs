using Zenith.Binary;

namespace Zenith.Packets;

/// <summary>ClientboundCloseForm (0x136) — server clears client form stack.</summary>
sealed class ClientboundCloseFormPacket : DataPacket, IEncodable, IDecodable
{
    public override int Id => (int)ProtocolInfo.CLIENTBOUND_CLOSE_FORM_PACKET;

    public void Decode(ref BinaryStream stream) { } // no fields: there is nothing to read

    public Span<byte> Encode()
    {
        var writer = new BinaryStream();
        writer.WriteUnsignedVarInt(Id);
        return writer.GetBufferDisposing();
    }
}
