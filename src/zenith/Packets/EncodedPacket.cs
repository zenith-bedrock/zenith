using Zenith.Binary;

namespace Zenith.Packets;

/// <summary>
/// A packet encoded once and sent as those bytes every time after (ADR §190): what the server sends every joining client unchanged (the
/// item registry, creative content, crafting data, the vanilla join data). It is only ever sent, never decoded.
/// </summary>
sealed class EncodedPacket : DataPacket, IEncodable
{
    private readonly int _id;
    private readonly byte[] _encoded;

    private EncodedPacket(int id, byte[] encoded)
    {
        _id = id;
        _encoded = encoded;
        Header.Id = id;
    }

    /// <summary>Encodes <paramref name="packet"/> now; the result sends exactly what <paramref name="packet"/> would.</summary>
    public static EncodedPacket Of(IEncodable packet) => new(packet.Id, packet.Encode().ToArray());

    public override int Id => _id;

    /// <summary>The packet's whole encoding (header and body).</summary>
    public ReadOnlySpan<byte> Bytes => _encoded;

    public Span<byte> Encode() => _encoded;
}
