using Zenith.Binary;

namespace Zenith.Packets;

/// <summary>
/// One vanilla biome as BDS sends it: the climate, colour and tag indexes. <see cref="NameIndex"/> and the tags index the packet's string
/// list. The chunk-generation data the schema allows is not sent by BDS and is not modelled.
/// </summary>
sealed record BiomeDefinition(
    ushort NameIndex, ushort BiomeId, float Temperature, float Downfall, float FoliageSnow, float Depth, float Scale,
    int MapWaterColorArgb, bool Rain, ushort[]? Tags);

/// <summary>BiomeDefinitionList (0x7a): every vanilla biome and the string list their names and tags index (ADR §185).</summary>
sealed class BiomeDefinitionListPacket : DataPacket, IEncodable, IDecodable
{
    public override int Id => (int)ProtocolInfo.BIOME_DEFINITION_LIST_PACKET;

    public BiomeDefinition[] Biomes { get; set; } = [];
    public string[] Strings { get; set; } = [];

    public Span<byte> Encode()
    {
        var w = new BinaryStream();
        w.WriteUnsignedVarInt(Id);
        w.WriteUnsignedVarInt(Biomes.Length);
        foreach (var b in Biomes)
        {
            w.WriteUShort(b.NameIndex, BinaryStream.Endianess.Little);
            w.WriteUShort(b.BiomeId, BinaryStream.Endianess.Little);
            JoinWire.Float(ref w, b.Temperature); JoinWire.Float(ref w, b.Downfall); JoinWire.Float(ref w, b.FoliageSnow);
            JoinWire.Float(ref w, b.Depth); JoinWire.Float(ref w, b.Scale);
            w.WriteInt(b.MapWaterColorArgb, BinaryStream.Endianess.Little);
            w.WriteBool(b.Rain);
            w.WriteBool(b.Tags is not null);
            if (b.Tags is { } tags)
            {
                w.WriteUnsignedVarInt(tags.Length);
                foreach (var t in tags) w.WriteUShort(t, BinaryStream.Endianess.Little);
            }
            w.WriteBool(false); // chunk generation data: not sent by BDS, not modelled
        }
        JoinWire.Strings(ref w, Strings);
        return w.GetBufferDisposing();
    }

    public void Decode(ref BinaryStream r)
    {
        var biomes = new BiomeDefinition[r.ReadUnsignedVarInt()];
        for (var i = 0; i < biomes.Length; i++)
        {
            var nameIndex = r.ReadUShort(BinaryStream.Endianess.Little);
            var biomeId = r.ReadUShort(BinaryStream.Endianess.Little);
            var temperature = JoinWire.ReadFloat(ref r); var downfall = JoinWire.ReadFloat(ref r); var snow = JoinWire.ReadFloat(ref r);
            var depth = JoinWire.ReadFloat(ref r); var scale = JoinWire.ReadFloat(ref r);
            var water = r.ReadInt(BinaryStream.Endianess.Little);
            var rain = r.ReadBool();
            ushort[]? tags = null;
            if (r.ReadBool())
            {
                tags = new ushort[r.ReadUnsignedVarInt()];
                for (var k = 0; k < tags.Length; k++) tags[k] = r.ReadUShort(BinaryStream.Endianess.Little);
            }
            if (r.ReadBool())
                throw new InvalidDataException($"Biome {nameIndex} carries chunk generation data, which Zenith does not model.");
            biomes[i] = new BiomeDefinition(nameIndex, biomeId, temperature, downfall, snow, depth, scale, water, rain, tags);
        }
        Biomes = biomes;
        Strings = JoinWire.ReadStrings(ref r);
    }
}
