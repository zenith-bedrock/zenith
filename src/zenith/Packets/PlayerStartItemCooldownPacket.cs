using Zenith.Binary;

namespace Zenith.Packets;

/// <summary>
/// PlayerStartItemCooldown (176, 0xb0) — server → client: the items of a cooldown category cannot be used for a while (a shield an axe
/// disabled, ADR §227). The category as a string, then the duration in ticks as a signed varint: Falcon's
/// <c>PlayerStartItemCooldownPacket::write</c> and the protocol schema's <c>PlayerStartItemCooldownPacketPayload</c>.
/// </summary>
sealed class PlayerStartItemCooldownPacket : DataPacket, IEncodable
{
    public override int Id => (int)ProtocolInfo.PLAYER_START_ITEM_COOLDOWN_PACKET;

    public string ItemCategory { get; set; } = "";
    public int DurationTicks { get; set; }

    public Span<byte> Encode()
    {
        var writer = new BinaryStream();
        writer.WriteUnsignedVarInt(Id);
        writer.WriteVarString(ItemCategory);
        writer.WriteVarInt(DurationTicks);
        return writer.GetBufferDisposing();
    }
}
