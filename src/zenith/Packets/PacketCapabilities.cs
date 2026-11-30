using Zenith.Binary;

namespace Zenith.Packets;

/// <summary>
/// A packet the server can write to the wire (ADR §194): its whole encoding, header included. The send path takes only these, so a
/// packet that models no encoding cannot be sent.
/// </summary>
interface IEncodable
{
    int Id { get; }

    Span<byte> Encode();
}

/// <summary>
/// A packet that can be read from bytes (ADR §194): from the wire, from embedded BDS bytes at boot, by the data importer or by a test.
/// <see cref="DataPacket.From{T}"/> takes only these, so a packet that models no decoding cannot be decoded.
/// </summary>
interface IDecodable
{
    void Decode(ref BinaryStream stream);
}
