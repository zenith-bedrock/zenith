using Zenith.Binary;
using Zenith.Packets.Generation;

namespace Zenith.Packets;

/// <summary>
/// ResourcePackStack (0x07): the packs the client should apply, in order, with the experiments they need. Layout from Falcon's
/// <c>ResourcePackStackPacket.cpp</c> (protocol 2225: one pack list, no separate behaviour-pack list). Zenith offers no packs.
/// </summary>
[GamePacket((int)ProtocolInfo.RESOURCE_PACK_STACK_PACKET)]
sealed partial class ResourcePackStackPacket : DataPacket
{
    [Wire]
    public bool MustAccept { get; set; }

    [WireNestedArray]
    public StackPackEntry[] Packs { get; set; } = [];

    [WireString]
    public string GameVersion { get; set; } = "";

    /// <summary>The experiment list's count is a little-endian uint32.</summary>
    [WireNestedArray(CountEncoding.FixedUInt, BinaryStream.Endianess.Little)]
    public ExperimentEntry[] Experiments { get; set; } = [];

    [Wire]
    public bool ExperimentsPreviouslyToggled { get; set; }

    [Wire]
    public bool HasEditorPacks { get; set; }
}

/// <summary>One pack in the stack: its id, version and sub-pack name.</summary>
readonly record struct StackPackEntry(string PackId, string Version, string SubPackName)
{
    public static StackPackEntry Read(ref BinaryStream stream) => new(stream.ReadVarString(), stream.ReadVarString(), stream.ReadVarString());

    public void Write(ref BinaryStream writer)
    {
        writer.WriteVarString(PackId);
        writer.WriteVarString(Version);
        writer.WriteVarString(SubPackName);
    }
}

/// <summary>One experiment toggle, as the pack stack lists it.</summary>
readonly record struct ExperimentEntry(string Name, bool Enabled)
{
    public static ExperimentEntry Read(ref BinaryStream stream) => new(stream.ReadVarString(), stream.ReadBool());

    public void Write(ref BinaryStream writer)
    {
        writer.WriteVarString(Name);
        writer.WriteBool(Enabled);
    }
}
