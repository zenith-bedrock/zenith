using Zenith.Binary;

namespace Zenith.Packets;

readonly record struct TrimPattern(string ItemName, string PatternId);
readonly record struct TrimMaterial(string MaterialId, string Color, string ItemName);

/// <summary>TrimData (0x12e): the armor trim patterns and materials, patterns first (ADR §185).</summary>
sealed class TrimDataPacket : DataPacket, IEncodable, IDecodable
{
    public override int Id => (int)ProtocolInfo.TRIM_DATA_PACKET;

    public TrimPattern[] Patterns { get; set; } = [];
    public TrimMaterial[] Materials { get; set; } = [];

    public Span<byte> Encode()
    {
        var writer = new BinaryStream();
        writer.WriteUnsignedVarInt(Id);
        writer.WriteUnsignedVarInt(Patterns.Length);
        foreach (var p in Patterns)
        {
            writer.WriteVarString(p.ItemName);
            writer.WriteVarString(p.PatternId);
        }
        writer.WriteUnsignedVarInt(Materials.Length);
        foreach (var m in Materials)
        {
            writer.WriteVarString(m.MaterialId);
            writer.WriteVarString(m.Color);
            writer.WriteVarString(m.ItemName);
        }
        return writer.GetBufferDisposing();
    }

    public void Decode(ref BinaryStream stream)
    {
        var patterns = new TrimPattern[stream.ReadUnsignedVarInt()];
        for (var i = 0; i < patterns.Length; i++) patterns[i] = new TrimPattern(stream.ReadVarString(), stream.ReadVarString());
        var materials = new TrimMaterial[stream.ReadUnsignedVarInt()];
        for (var i = 0; i < materials.Length; i++) materials[i] = new TrimMaterial(stream.ReadVarString(), stream.ReadVarString(), stream.ReadVarString());
        Patterns = patterns;
        Materials = materials;
    }
}

/// <summary>PlayerFog (0xa0): the active fog stack, a list of fog identifiers (empty in vanilla).</summary>
sealed class PlayerFogPacket : DataPacket, IEncodable, IDecodable
{
    public override int Id => (int)ProtocolInfo.PLAYER_FOG_PACKET;

    public string[] FogStack { get; set; } = [];

    public Span<byte> Encode()
    {
        var writer = new BinaryStream();
        writer.WriteUnsignedVarInt(Id);
        writer.WriteUnsignedVarInt(FogStack.Length);
        foreach (var fog in FogStack) writer.WriteVarString(fog);
        return writer.GetBufferDisposing();
    }

    public void Decode(ref BinaryStream stream)
    {
        var fog = new string[stream.ReadUnsignedVarInt()];
        for (var i = 0; i < fog.Length; i++) fog[i] = stream.ReadVarString();
        FogStack = fog;
    }
}

/// <summary>
/// CameraSpline (0x152): custom camera splines. Vanilla defines none and Zenith has no camera command, so the model is the empty list;
/// a capture that carries splines is refused rather than half-read.
/// </summary>
sealed class CameraSplinePacket : DataPacket, IEncodable, IDecodable
{
    public override int Id => (int)ProtocolInfo.CAMERA_SPLINE_PACKET;

    public Span<byte> Encode()
    {
        var writer = new BinaryStream();
        writer.WriteUnsignedVarInt(Id);
        writer.WriteUnsignedVarInt(0);
        return writer.GetBufferDisposing();
    }

    public void Decode(ref BinaryStream stream)
    {
        if (stream.ReadUnsignedVarInt() != 0)
            throw new InvalidDataException("CameraSpline carries splines; Zenith models only the empty list vanilla sends.");
    }
}
