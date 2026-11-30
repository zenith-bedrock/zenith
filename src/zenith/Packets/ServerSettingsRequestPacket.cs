using Zenith.Binary;

namespace Zenith.Packets;

/// <summary>ServerSettingsRequest (0x66) — client → server (empty body).</summary>
sealed class ServerSettingsRequestPacket : DataPacket, IEncodable, IDecodable
{
    public override int Id => (int)ProtocolInfo.SERVER_SETTINGS_REQUEST_PACKET;

    public void Decode(ref BinaryStream stream) { } // no fields: there is nothing to read

    public Span<byte> Encode()
    {
        var writer = new BinaryStream();
        writer.WriteUnsignedVarInt(Id);
        return writer.GetBufferDisposing();
    }
}
