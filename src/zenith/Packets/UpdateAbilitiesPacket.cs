using Zenith.Binary;

namespace Zenith.Packets;

/// <summary>UpdateAbilities (0xBB) — local ability seed / refresh (ADR §37).</summary>
sealed class UpdateAbilitiesPacket : DataPacket, IEncodable
{
    public override int Id => (int)ProtocolInfo.UPDATE_ABILITIES_PACKET;

    public long UniqueId { get; set; }
    public uint Values { get; set; }

    /// <summary>Member or operator (ADR §211).</summary>
    public byte PlayerPermission { get; set; } = AbilityBits.PlayerPermissionMember;

    public static UpdateAbilitiesPacket Create(long uniqueId, int wireGameMode, bool flying = true, bool isOperator = false) =>
        new()
        {
            UniqueId = uniqueId,
            Values = AbilityData.ValuesForGameMode(wireGameMode, flying),
            PlayerPermission = isOperator ? AbilityBits.PlayerPermissionOperator : AbilityBits.PlayerPermissionMember
        };

    public Span<byte> Encode()
    {
        var writer = new BinaryStream();
        writer.WriteUnsignedVarInt(Id);
        AbilityData.Write(ref writer, UniqueId, Values, PlayerPermission);
        return writer.GetBufferDisposing();
    }
}
