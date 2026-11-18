using Zenith.Packets.Generation;

namespace Zenith.Packets;

/// <summary>ContainerSetData (0x33) — updates container progress/fuel properties (brewing stand, furnace).</summary>
[GamePacket((int)ProtocolInfo.CONTAINER_SET_DATA_PACKET)]
sealed partial class ContainerSetDataPacket : DataPacket
{
    public const int PropertyBrewTime = 0;
    public const int PropertyFuelAmount = 1;
    public const int PropertyFuelTotal = 2;

    [Wire]
    public byte WindowId { get; set; }

    [WireVar]
    public int PropertyId { get; set; }

    [WireVar]
    public int Value { get; set; }
}
