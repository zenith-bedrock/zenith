using Zenith.Binary;

namespace Zenith.Packets;

/// <summary>One UpdateAttributes entry (name + min/max/value/defaults — frozen HUD seed §34).</summary>
readonly record struct AttributeEntry(
    string Name,
    float Min,
    float Max,
    float Value,
    float DefaultMin,
    float DefaultMax,
    float Default);

/// <summary>
/// UpdateAttributes (0x1d) — spawn HUD attributes (ADR §34 / §40).
/// Player vitals and experience come from domain; movement remains a constant seed.
/// </summary>
sealed class UpdateAttributesPacket : DataPacket, IEncodable
{
    public override int Id => (int)ProtocolInfo.UPDATE_ATTRIBUTES_PACKET;

    public ulong ActorRuntimeId { get; set; }
    public AttributeEntry[] Attributes { get; set; } = [];
    public ulong Tick { get; set; }

    /// <summary>Back-compat: full defaults at 20/20, level 0.</summary>
    public static UpdateAttributesPacket CreateFrozenDefaults(ulong actorRuntimeId) =>
        CreateDefaults(actorRuntimeId, health: 20f, hunger: 20f, experienceLevel: 0, experienceProgress: 0f);

    /// <summary>Spawn/update attributes using Player vitals (ADR §40) plus level/experience (Phase XI.4).</summary>
    public static UpdateAttributesPacket CreateDefaults(
        ulong actorRuntimeId, float health, float hunger, int experienceLevel = 0, float experienceProgress = 0f,
        float saturation = 5f, float exhaustion = 0f, float maxHealth = 20f, float absorption = 0f) =>
        new()
        {
            ActorRuntimeId = actorRuntimeId,
            Tick = 0,
            Attributes =
            [
                Entry("minecraft:health", 0f, maxHealth, health, defaultMax: 20f, defaultValue: 20f),
                Entry("minecraft:absorption", 0f, float.MaxValue, absorption, defaultMax: float.MaxValue, defaultValue: 0f),
                Entry("minecraft:movement", 0f, float.MaxValue, 0.1f, defaultMax: float.MaxValue, defaultValue: 0.1f),
                Entry("minecraft:player.hunger", 0f, 20f, hunger, defaultMax: 20f, defaultValue: 20f),
                Entry("minecraft:player.saturation", 0f, 20f, saturation, defaultMax: 20f, defaultValue: 20f),
                Entry("minecraft:player.exhaustion", 0f, 5f, exhaustion, defaultMax: 5f, defaultValue: 0f),
                Entry("minecraft:player.level", 0f, 24791f, experienceLevel, defaultMax: 24791f, defaultValue: 0f),
                Entry("minecraft:player.experience", 0f, 1f, experienceProgress, defaultMax: 1f, defaultValue: 0f)
            ]
        };

    /// <summary>
    /// Focused health replication for an actor already known to the recipient. This is a packet
    /// convenience, not a generic attribute model.
    /// </summary>
    public static UpdateAttributesPacket CreateHealth(ulong actorRuntimeId, float health, float maximum) =>
        new()
        {
            ActorRuntimeId = actorRuntimeId,
            Tick = 0,
            Attributes = [Entry("minecraft:health", 0f, maximum, health, defaultMax: 20f, defaultValue: 20f)]
        };

    /// <summary>
    /// The default fields are the attribute's own defaults (a player's full health is 20 whatever it is now), as Dragonfly and the
    /// protocol schema send them (ADR §210). They used to copy the current value, so a hurt player was told their default health was 5.
    /// </summary>
    private static AttributeEntry Entry(string name, float min, float max, float value, float defaultMax, float defaultValue) =>
        new(name, min, max, value, 0f, defaultMax, defaultValue);

    public Span<byte> Encode()
    {
        var writer = new BinaryStream();
        writer.WriteUnsignedVarInt(Id);
        writer.WriteUnsignedVarLong((long)ActorRuntimeId);
        writer.WriteUnsignedVarInt(Attributes.Length);
        foreach (var a in Attributes)
        {
            writer.WriteFloat(a.Min, BinaryStream.Endianess.Little);
            writer.WriteFloat(a.Max, BinaryStream.Endianess.Little);
            writer.WriteFloat(a.Value, BinaryStream.Endianess.Little);
            writer.WriteFloat(a.DefaultMin, BinaryStream.Endianess.Little);
            writer.WriteFloat(a.DefaultMax, BinaryStream.Endianess.Little);
            writer.WriteFloat(a.Default, BinaryStream.Endianess.Little);
            writer.WriteVarString(a.Name);
            writer.WriteUnsignedVarInt(0); // modifiers empty
        }

        writer.WriteUnsignedVarLong((long)Tick);
        return writer.GetBufferDisposing();
    }
}
