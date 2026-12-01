using Zenith.Packets.Generation;
using Zenith.Binary;

namespace Zenith.Packets;

/// <summary>
/// ChangeDimension (0x3d) — moves the client to another dimension: it drops its terrain and actors and shows the loading screen until
/// the new dimension's chunks arrive, then answers with PlayerAction <c>DimensionChangeSuccess</c> (ADR §303). Field order as the
/// Mojang schema and Falcon's 2225 codec: the dimension, the position (feet, as Falcon sends it), whether it is a respawn, and an
/// optional loading-screen id (absent, as Falcon and BDS without a screen send it).
/// </summary>
[GamePacket((int)ProtocolInfo.CHANGE_DIMENSION_PACKET)]
sealed partial class ChangeDimensionPacket : DataPacket
{
    [WireVar]
    public int Dimension { get; set; }

    [Wire(BinaryStream.Endianess.Little)]
    public float PositionX { get; set; }

    [Wire(BinaryStream.Endianess.Little)]
    public float PositionY { get; set; }

    [Wire(BinaryStream.Endianess.Little)]
    public float PositionZ { get; set; }

    [Wire]
    public bool Respawn { get; set; }

    [Wire(BinaryStream.Endianess.Little)]
    [WireOptional]
    public uint? LoadingScreenId { get; set; }
}
