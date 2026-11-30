using Zenith.Binary;

namespace Zenith.Packets;

readonly record struct Float2(float X, float Y);
readonly record struct Float3(float X, float Y, float Z);

sealed record CameraAimAssistDefinition(string? PresetId, byte? TargetMode, Float2? ViewAngle, float? Distance);

/// <summary>
/// One camera preset, fields in wire order (protocol 2225 schema ordinals). A null field is absent on the wire (a false presence flag);
/// enums are their byte value.
/// </summary>
sealed record CameraPreset(
    string Name,
    string InheritFrom,
    float? PosX, float? PosY, float? PosZ,
    float? RotX, float? RotY,
    float? RotationSpeed,
    bool? SnapToTarget,
    Float2? HorizontalRotationLimit,
    Float2? VerticalRotationLimit,
    bool? ContinueTargeting,
    float? BlockListeningRadius,
    Float2? ViewOffset,
    Float3? EntityOffset,
    float? Radius,
    float? YawLimitMin,
    float? YawLimitMax,
    byte? Listener,
    bool? PlayerEffects,
    CameraAimAssistDefinition? AimAssist,
    byte? ControlScheme,
    bool ApplyInheritedStartingRotation,
    Float2? StartingRotation);

/// <summary>CameraPresets (0xc6): the camera presets the client may switch to (ADR §185).</summary>
sealed class CameraPresetsPacket : DataPacket, IEncodable, IDecodable
{
    public override int Id => (int)ProtocolInfo.CAMERA_PRESETS_PACKET;

    public CameraPreset[] Presets { get; set; } = [];

    public Span<byte> Encode()
    {
        var w = new BinaryStream();
        w.WriteUnsignedVarInt(Id);
        w.WriteUnsignedVarInt(Presets.Length);
        foreach (var p in Presets)
        {
            w.WriteVarString(p.Name);
            w.WriteVarString(p.InheritFrom);
            JoinWire.Opt(ref w, p.PosX); JoinWire.Opt(ref w, p.PosY); JoinWire.Opt(ref w, p.PosZ);
            JoinWire.Opt(ref w, p.RotX); JoinWire.Opt(ref w, p.RotY);
            JoinWire.Opt(ref w, p.RotationSpeed);
            JoinWire.Opt(ref w, p.SnapToTarget);
            JoinWire.Opt(ref w, p.HorizontalRotationLimit);
            JoinWire.Opt(ref w, p.VerticalRotationLimit);
            JoinWire.Opt(ref w, p.ContinueTargeting);
            JoinWire.Opt(ref w, p.BlockListeningRadius);
            JoinWire.Opt(ref w, p.ViewOffset);
            w.WriteBool(p.EntityOffset.HasValue);
            if (p.EntityOffset is { } e) { JoinWire.Float(ref w, e.X); JoinWire.Float(ref w, e.Y); JoinWire.Float(ref w, e.Z); }
            JoinWire.Opt(ref w, p.Radius);
            JoinWire.Opt(ref w, p.YawLimitMin); JoinWire.Opt(ref w, p.YawLimitMax);
            JoinWire.Opt(ref w, p.Listener);
            JoinWire.Opt(ref w, p.PlayerEffects);
            w.WriteBool(p.AimAssist is not null);
            if (p.AimAssist is { } a)
            {
                JoinWire.Opt(ref w, a.PresetId);
                JoinWire.Opt(ref w, a.TargetMode);
                JoinWire.Opt(ref w, a.ViewAngle);
                JoinWire.Opt(ref w, a.Distance);
            }
            JoinWire.Opt(ref w, p.ControlScheme);
            w.WriteBool(p.ApplyInheritedStartingRotation);
            JoinWire.Opt(ref w, p.StartingRotation);
        }
        return w.GetBufferDisposing();
    }

    public void Decode(ref BinaryStream r)
    {
        var presets = new CameraPreset[r.ReadUnsignedVarInt()];
        for (var i = 0; i < presets.Length; i++)
        {
            var name = r.ReadVarString();
            var inherit = r.ReadVarString();
            var posX = JoinWire.OptFloat(ref r); var posY = JoinWire.OptFloat(ref r); var posZ = JoinWire.OptFloat(ref r);
            var rotX = JoinWire.OptFloat(ref r); var rotY = JoinWire.OptFloat(ref r);
            var speed = JoinWire.OptFloat(ref r);
            var snap = JoinWire.OptBool(ref r);
            var horizontal = JoinWire.OptFloat2(ref r);
            var vertical = JoinWire.OptFloat2(ref r);
            var continueTargeting = JoinWire.OptBool(ref r);
            var listening = JoinWire.OptFloat(ref r);
            var viewOffset = JoinWire.OptFloat2(ref r);
            Float3? entityOffset = r.ReadBool() ? new Float3(JoinWire.ReadFloat(ref r), JoinWire.ReadFloat(ref r), JoinWire.ReadFloat(ref r)) : null;
            var radius = JoinWire.OptFloat(ref r);
            var yawMin = JoinWire.OptFloat(ref r); var yawMax = JoinWire.OptFloat(ref r);
            var listener = JoinWire.OptByte(ref r);
            var effects = JoinWire.OptBool(ref r);
            CameraAimAssistDefinition? aim = r.ReadBool()
                ? new CameraAimAssistDefinition(JoinWire.OptString(ref r), JoinWire.OptByte(ref r), JoinWire.OptFloat2(ref r), JoinWire.OptFloat(ref r))
                : null;
            var scheme = JoinWire.OptByte(ref r);
            var applyInherited = r.ReadBool();
            var starting = JoinWire.OptFloat2(ref r);
            presets[i] = new CameraPreset(name, inherit, posX, posY, posZ, rotX, rotY, speed, snap, horizontal, vertical, continueTargeting,
                listening, viewOffset, entityOffset, radius, yawMin, yawMax, listener, effects, aim, scheme, applyInherited, starting);
        }
        Presets = presets;
    }
}

readonly record struct AimAssistPriority(string Name, int Priority);

sealed record CameraAimAssistCategory(
    string Name,
    AimAssistPriority[] Entities,
    AimAssistPriority[] Blocks,
    AimAssistPriority[] BlockTags,
    AimAssistPriority[] EntityTypeFamilies,
    int? EntityDefault,
    int? BlockDefault);

readonly record struct AimAssistItemSetting(string Item, string Category);

sealed record CameraAimAssistPreset(
    string Identifier,
    string[] ExcludedBlocks,
    string[] ExcludedEntities,
    string[] ExcludedBlockTags,
    string[] ExcludedEntityTypeFamilies,
    string[] LiquidTargetingItems,
    AimAssistItemSetting[] ItemSettings,
    string? DefaultItemSettings,
    string? HandSettings);

/// <summary>
/// CameraAimAssistPresets (0x140): aim-assist categories, then presets, then the operation byte. Maps and lists are written with
/// their count only (no presence flag); only the scalar fields marked optional carry one (checked against the 2225 capture).
/// </summary>
sealed class CameraAimAssistPresetsPacket : DataPacket, IEncodable, IDecodable
{
    public override int Id => (int)ProtocolInfo.CAMERA_AIM_ASSIST_PRESETS_PACKET;

    public CameraAimAssistCategory[] Categories { get; set; } = [];
    public CameraAimAssistPreset[] Presets { get; set; } = [];
    /// <summary>0 = Set, 1 = AddToExisting.</summary>
    public byte Operation { get; set; }

    public Span<byte> Encode()
    {
        var w = new BinaryStream();
        w.WriteUnsignedVarInt(Id);
        w.WriteUnsignedVarInt(Categories.Length);
        foreach (var c in Categories)
        {
            w.WriteVarString(c.Name);
            WritePriorities(ref w, c.Entities); WritePriorities(ref w, c.Blocks);
            WritePriorities(ref w, c.BlockTags); WritePriorities(ref w, c.EntityTypeFamilies);
            JoinWire.Opt(ref w, c.EntityDefault); JoinWire.Opt(ref w, c.BlockDefault);
        }
        w.WriteUnsignedVarInt(Presets.Length);
        foreach (var p in Presets)
        {
            w.WriteVarString(p.Identifier);
            JoinWire.Strings(ref w, p.ExcludedBlocks); JoinWire.Strings(ref w, p.ExcludedEntities);
            JoinWire.Strings(ref w, p.ExcludedBlockTags); JoinWire.Strings(ref w, p.ExcludedEntityTypeFamilies);
            JoinWire.Strings(ref w, p.LiquidTargetingItems);
            w.WriteUnsignedVarInt(p.ItemSettings.Length);
            foreach (var s in p.ItemSettings) { w.WriteVarString(s.Item); w.WriteVarString(s.Category); }
            JoinWire.Opt(ref w, p.DefaultItemSettings);
            JoinWire.Opt(ref w, p.HandSettings);
        }
        w.WriteByte(Operation);
        return w.GetBufferDisposing();
    }

    public void Decode(ref BinaryStream r)
    {
        var categories = new CameraAimAssistCategory[r.ReadUnsignedVarInt()];
        for (var i = 0; i < categories.Length; i++)
            categories[i] = new CameraAimAssistCategory(r.ReadVarString(), ReadPriorities(ref r), ReadPriorities(ref r), ReadPriorities(ref r),
                ReadPriorities(ref r), JoinWire.OptInt(ref r), JoinWire.OptInt(ref r));
        var presets = new CameraAimAssistPreset[r.ReadUnsignedVarInt()];
        for (var i = 0; i < presets.Length; i++)
        {
            var id = r.ReadVarString();
            var blocks = JoinWire.ReadStrings(ref r); var entities = JoinWire.ReadStrings(ref r);
            var tags = JoinWire.ReadStrings(ref r); var families = JoinWire.ReadStrings(ref r);
            var liquid = JoinWire.ReadStrings(ref r);
            var items = new AimAssistItemSetting[r.ReadUnsignedVarInt()];
            for (var k = 0; k < items.Length; k++) items[k] = new AimAssistItemSetting(r.ReadVarString(), r.ReadVarString());
            presets[i] = new CameraAimAssistPreset(id, blocks, entities, tags, families, liquid, items, JoinWire.OptString(ref r), JoinWire.OptString(ref r));
        }
        Categories = categories;
        Presets = presets;
        Operation = r.ReadByte();
    }

    private static void WritePriorities(ref BinaryStream w, AimAssistPriority[] priorities)
    {
        w.WriteUnsignedVarInt(priorities.Length);
        foreach (var p in priorities) { w.WriteVarString(p.Name); w.WriteInt(p.Priority, BinaryStream.Endianess.Little); }
    }

    private static AimAssistPriority[] ReadPriorities(ref BinaryStream r)
    {
        var priorities = new AimAssistPriority[r.ReadUnsignedVarInt()];
        for (var i = 0; i < priorities.Length; i++) priorities[i] = new AimAssistPriority(r.ReadVarString(), r.ReadInt(BinaryStream.Endianess.Little));
        return priorities;
    }
}

/// <summary>The little shared wire helpers of the typed join packets: optional fields are a presence bool, floats little-endian.</summary>
static class JoinWire
{
    public static void Float(ref BinaryStream w, float v) => w.WriteFloat(v, BinaryStream.Endianess.Little);
    public static float ReadFloat(ref BinaryStream r) => r.ReadFloat(BinaryStream.Endianess.Little);

    public static void Opt(ref BinaryStream w, float? v) { w.WriteBool(v.HasValue); if (v is { } x) Float(ref w, x); }
    public static void Opt(ref BinaryStream w, bool? v) { w.WriteBool(v.HasValue); if (v is { } x) w.WriteBool(x); }
    public static void Opt(ref BinaryStream w, byte? v) { w.WriteBool(v.HasValue); if (v is { } x) w.WriteByte(x); }
    public static void Opt(ref BinaryStream w, int? v) { w.WriteBool(v.HasValue); if (v is { } x) w.WriteInt(x, BinaryStream.Endianess.Little); }
    public static void Opt(ref BinaryStream w, string? v) { w.WriteBool(v is not null); if (v is not null) w.WriteVarString(v); }
    public static void Opt(ref BinaryStream w, Float2? v) { w.WriteBool(v.HasValue); if (v is { } x) { Float(ref w, x.X); Float(ref w, x.Y); } }

    public static float? OptFloat(ref BinaryStream r) => r.ReadBool() ? ReadFloat(ref r) : null;
    public static bool? OptBool(ref BinaryStream r) => r.ReadBool() ? r.ReadBool() : null;
    public static byte? OptByte(ref BinaryStream r) => r.ReadBool() ? r.ReadByte() : null;
    public static int? OptInt(ref BinaryStream r) => r.ReadBool() ? r.ReadInt(BinaryStream.Endianess.Little) : null;
    public static string? OptString(ref BinaryStream r) => r.ReadBool() ? r.ReadVarString() : null;
    public static Float2? OptFloat2(ref BinaryStream r) => r.ReadBool() ? new Float2(ReadFloat(ref r), ReadFloat(ref r)) : null;

    public static void Strings(ref BinaryStream w, string[] values)
    {
        w.WriteUnsignedVarInt(values.Length);
        foreach (var v in values) w.WriteVarString(v);
    }

    public static string[] ReadStrings(ref BinaryStream r)
    {
        var values = new string[r.ReadUnsignedVarInt()];
        for (var i = 0; i < values.Length; i++) values[i] = r.ReadVarString();
        return values;
    }

    public static void Floats(ref BinaryStream w, float[] values)
    {
        w.WriteUnsignedVarInt(values.Length);
        foreach (var v in values) Float(ref w, v);
    }

    public static float[] ReadFloats(ref BinaryStream r)
    {
        var values = new float[r.ReadUnsignedVarInt()];
        for (var i = 0; i < values.Length; i++) values[i] = ReadFloat(ref r);
        return values;
    }
}
