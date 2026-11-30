using Zenith.Binary;
using Zenith.Packets.Generation;

namespace Zenith.Packets;

/// <summary>
/// ResourcePacksInfo (0x06): the packs the server offers. Layout from Falcon's <c>ResourcePacksInfoPacket.cpp</c> (protocol 2225).
/// The pack list's count is a varint, not a fixed int16 (ADR §90). Zenith offers no packs and no world template.
/// </summary>
[GamePacket((int)ProtocolInfo.RESOURCE_PACKS_INFO_PACKET)]
sealed partial class ResourcePacksInfoPacket : DataPacket
{
    public const byte COMPRESS_NOTHING = 0;
    public const byte COMPRESS_EVERYTHING = 1;

    [Wire]
    public bool MustAccept { get; set; }

    [Wire]
    public bool HasAddons { get; set; }

    [Wire]
    public bool HasScripts { get; set; }

    [Wire]
    public bool ForceDisableVibrantVisuals { get; set; }

    [WireUuid]
    public Guid WorldTemplateUuid { get; set; }

    [WireString]
    public string WorldTemplateVersion { get; set; } = "";

    [WireNestedArray]
    public ResourcePackInfoEntry[] Packs { get; set; } = [];
}

/// <summary>One offered pack.</summary>
readonly record struct ResourcePackInfoEntry(
    Guid PackId, string Version, long Size, string ContentKey, string SubPackName, string ContentId, bool HasScripts, bool IsAddon,
    bool RaytracingCapable, string CdnUrl)
{
    public static ResourcePackInfoEntry Read(ref BinaryStream stream) => new(
        stream.ReadUuid(), stream.ReadVarString(), stream.ReadLong(BinaryStream.Endianess.Little), stream.ReadVarString(),
        stream.ReadVarString(), stream.ReadVarString(), stream.ReadBool(), stream.ReadBool(), stream.ReadBool(), stream.ReadVarString());

    public void Write(ref BinaryStream writer)
    {
        writer.WriteUuid(PackId);
        writer.WriteVarString(Version);
        writer.WriteLong(Size, BinaryStream.Endianess.Little);
        writer.WriteVarString(ContentKey);
        writer.WriteVarString(SubPackName);
        writer.WriteVarString(ContentId);
        writer.WriteBool(HasScripts);
        writer.WriteBool(IsAddon);
        writer.WriteBool(RaytracingCapable);
        writer.WriteVarString(CdnUrl);
    }
}
