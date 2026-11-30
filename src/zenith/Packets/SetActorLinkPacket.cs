using Zenith.Binary;
using Zenith.Packets.Generation;

namespace Zenith.Packets;

/// <summary>
/// SetActorLink (0x29) — mount/dismount rider-vehicle link (outbound only, Phase XX). Field order
/// (EntityLink struct) cross-checked against gophertunnel's <c>entity_link.go</c>
/// (<c>EntityLink.Marshal</c>) for protocol 2168: RiddenUniqueId, RiderUniqueId, Type, Immediate,
/// CausedByRider, VehicleAngularVelocity — the RIDDEN (vehicle) unique id is written FIRST, then the
/// RIDER (passenger). Phase XXIII-B cross-reference review found Zenith had these swapped (wrote
/// Rider first) despite this file's own prior comment claiming the opposite order was verified —
/// every mount/dismount link Zenith has ever sent (Minecart riding) was silently backwards on the
/// wire. Packet id corrected in Phase XXIII — was wired to 0x1b, which is actually ActorEvent's id;
/// see ProtocolInfo.SET_ACTOR_LINK_PACKET.
/// </summary>
[GamePacket((int)ProtocolInfo.SET_ACTOR_LINK_PACKET)]
sealed partial class SetActorLinkPacket : DataPacket
{
    public const byte TypeRemove = 0;
    public const byte TypeRider = 1;
    public const byte TypePassenger = 2;

    // Declaration order is wire order: the ridden (vehicle) id comes first.
    [WireVar]
    public long RiddenUniqueId { get; set; }

    [WireVar]
    public long RiderUniqueId { get; set; }

    [Wire]
    public byte LinkType { get; set; }

    [Wire]
    public bool Immediate { get; set; }

    [Wire]
    public bool CausedByRider { get; set; }

    /// <summary>Zenith has no angular vehicle physics, so it sends 0.</summary>
    [Wire(BinaryStream.Endianess.Little)]
    public float VehicleAngularVelocity { get; set; }
}
