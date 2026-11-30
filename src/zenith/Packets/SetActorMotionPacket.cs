using Zenith.Binary;
using Zenith.Packets.Generation;

namespace Zenith.Packets;

/// <summary>
/// SetActorMotion (0x28) — server → peer, an instantaneous client-authoritative velocity impulse.
/// Field order/types cross-checked against gophertunnel's <c>packet.SetActorMotion.Marshal</c> for
/// protocol 2168: EntityRuntimeID (unsigned varlong), Velocity (Vec3 — three raw little-endian
/// float32, NOT varint-encoded), Tick (unsigned varint64). Used for player-facing knockback: unlike
/// mobs (server-authoritative position, pushed directly), a player's position is client-authoritative,
/// so the server can only hand the client a velocity and let its own physics integrate it — this is
/// the same mechanism vanilla uses (Phase XXIII-B, "no real knockback" finding).
/// </summary>
[GamePacket((int)ProtocolInfo.SET_ACTOR_MOTION_PACKET)]
sealed partial class SetActorMotionPacket : DataPacket
{
    [WireVar(unsigned: true)]
    public ulong ActorRuntimeId { get; set; }

    [Wire(BinaryStream.Endianess.Little)]
    public float VelocityX { get; set; }

    [Wire(BinaryStream.Endianess.Little)]
    public float VelocityY { get; set; }

    [Wire(BinaryStream.Endianess.Little)]
    public float VelocityZ { get; set; }

    [WireVar(unsigned: true)]
    public ulong Tick { get; set; }
}
