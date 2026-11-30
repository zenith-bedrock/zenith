using Zenith.Binary;

namespace Zenith.Packets;

/// <summary>UpdateAbilities (0xBB) — local ability seed / refresh (ADR §37).</summary>
sealed class UpdateAbilitiesPacket : DataPacket, IEncodable
{
    public override int Id => (int)ProtocolInfo.UPDATE_ABILITIES_PACKET;

    public long UniqueId { get; set; }
    public uint Values { get; set; }

    public static UpdateAbilitiesPacket Create(long uniqueId, int wireGameMode, bool flying = true) =>
        new()
        {
            UniqueId = uniqueId,
            Values = AbilityData.ValuesForGameMode(wireGameMode, flying)
        };

    public Span<byte> Encode()
    {
        var writer = new BinaryStream();
        writer.WriteUnsignedVarInt(Id);
        AbilityData.Write(ref writer, UniqueId, Values);
        return writer.GetBufferDisposing();
    }
}
