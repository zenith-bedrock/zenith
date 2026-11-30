using Zenith.Binary;

namespace Zenith.Packets;

/// <summary>Interact (0x21) — open-inventory and target identity.</summary>
sealed class InteractPacket : DataPacket, IDecodable
{
    public const int ActionOpenInventory = 6;

    public override int Id => (int)ProtocolInfo.INTERACT_PACKET;

    public int Action { get; set; }
    public long TargetActorRuntimeId { get; set; }

    public void Decode(ref BinaryStream stream)
    {
        Action = stream.ReadByte();
        TargetActorRuntimeId = stream.ReadUnsignedVarLong();
        if (stream.ReadBool())
        {
            _ = stream.ReadFloat(BinaryStream.Endianess.Little);
            _ = stream.ReadFloat(BinaryStream.Endianess.Little);
            _ = stream.ReadFloat(BinaryStream.Endianess.Little);
        }
    }
}
