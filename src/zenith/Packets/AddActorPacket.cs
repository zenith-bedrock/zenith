using Zenith.Binary;

namespace Zenith.Packets;

/// <summary>
/// AddActor (0x0d) — generic non-player entity spawn (outbound). Not AddPlayer/AddItemActor.
/// Field order cross-checked against gophertunnel's current (protocol 2168) <c>Marshal</c> and
/// endstone-bedrock-protocol's since=2168 shape — both agree byte-for-byte (ADR §95).
/// </summary>
sealed class AddActorPacket : DataPacket, IEncodable
{
    public override int Id => (int)ProtocolInfo.ADD_ACTOR_PACKET;

    public long EntityUniqueId { get; set; }
    public ulong EntityRuntimeId { get; set; }
    public string EntityType { get; set; } = "";
    public float PositionX { get; set; }
    public float PositionY { get; set; }
    public float PositionZ { get; set; }
    public float VelocityX { get; set; }
    public float VelocityY { get; set; }
    public float VelocityZ { get; set; }
    public float Pitch { get; set; }
    public float Yaw { get; set; }
    public float HeadYaw { get; set; }
    public float BodyYaw { get; set; }

    /// <summary>DATA_VARIANT metadata (e.g. falling_block's block runtime id) — null omits the entry.</summary>
    public int? Variant { get; set; }
    /// <summary>EXPERIENCE_VALUE metadata of an xp_orb — null omits the entry.</summary>
    public int? ExperiencePoints { get; set; }
    public bool ZombieMetadata { get; set; }
    public bool BatMetadata { get; set; }
    /// <summary>Phase XXIII-B — real per-species Bedrock hitbox (width, height), replacing the Scale-only placeholder metadata most mobs used.</summary>
    public (float Width, float Height)? Dimensions { get; set; }

    /// <summary>A mob in its baby form (ADR §233): the BABY flag and its scale, with <see cref="Dimensions"/> its box.</summary>
    public bool Baby { get; set; }

    public float Scale { get; set; } = 1f;

    public Span<byte> Encode()
    {
        var writer = new BinaryStream();
        writer.WriteUnsignedVarInt(Id);
        writer.WriteVarLong(EntityUniqueId);
        writer.WriteUnsignedVarLong((long)EntityRuntimeId);
        writer.WriteVarString(EntityType);
        writer.WriteFloat(PositionX, BinaryStream.Endianess.Little);
        writer.WriteFloat(PositionY, BinaryStream.Endianess.Little);
        writer.WriteFloat(PositionZ, BinaryStream.Endianess.Little);
        writer.WriteFloat(VelocityX, BinaryStream.Endianess.Little);
        writer.WriteFloat(VelocityY, BinaryStream.Endianess.Little);
        writer.WriteFloat(VelocityZ, BinaryStream.Endianess.Little);
        writer.WriteFloat(Pitch, BinaryStream.Endianess.Little);
        writer.WriteFloat(Yaw, BinaryStream.Endianess.Little);
        writer.WriteFloat(HeadYaw, BinaryStream.Endianess.Little);
        writer.WriteFloat(BodyYaw, BinaryStream.Endianess.Little);
        writer.WriteUnsignedVarInt(0); // Attributes — emitted separately by UpdateAttributesPacket.
        if (ZombieMetadata)
            EntityMetadataWriter.WriteZombieMetadata(ref writer, Dimensions!.Value.Width, Dimensions.Value.Height, Baby, Scale);
        else if (BatMetadata)
            EntityMetadataWriter.WriteBatMetadata(ref writer, Dimensions!.Value.Width, Dimensions.Value.Height);
        else if (ExperiencePoints is { } points)
            EntityMetadataWriter.WriteExperienceOrbMetadata(ref writer, points);
        else if (Variant is { } variant)
            EntityMetadataWriter.WriteFallingBlockMetadata(ref writer, variant);
        else if (Dimensions is { } dimensions)
            EntityMetadataWriter.WriteMobDimensionMetadata(ref writer, dimensions.Width, dimensions.Height, Baby, Scale);
        else
            EntityMetadataWriter.WriteScaleMetadata(ref writer);
        writer.WriteUnsignedVarInt(0); // EntityProperties.int list — empty
        writer.WriteUnsignedVarInt(0); // EntityProperties.float list — empty
        writer.WriteUnsignedVarInt(0); // EntityLinks — empty
        writer.WriteBool(false); // Passenger Block Data (optional, 2225) — absent
        return writer.GetBufferDisposing();
    }
}
