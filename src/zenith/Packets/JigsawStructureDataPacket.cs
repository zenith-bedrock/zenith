namespace Zenith.Packets;

/// <summary>JigsawStructureData (0x139): the vanilla jigsaw rules modern clients need before StartGame.</summary>
sealed class JigsawStructureDataPacket : NbtBodyPacket
{
    public override int Id => (int)ProtocolInfo.JIGSAW_STRUCTURE_DATA_PACKET;
}
