using Zenith.Binary;

namespace Zenith.Packets;

/// <summary>
/// CommandOutput (0x4F): the answer to a CommandRequest, echoing its origin so the client pairs them (ADR §211). Layout from Falcon's
/// 2225 codec: origin, output type name, success count (LE uint32), messages (id, success, parameters), optional data.
/// </summary>
sealed class CommandOutputPacket : DataPacket, IEncodable
{
    public override int Id => (int)ProtocolInfo.COMMAND_OUTPUT_PACKET;

    /// <summary>Every message goes to the sender, as Dragonfly answers.</summary>
    public const string TypeAllOutput = "alloutput";

    public CommandOriginData Origin { get; set; }
    public string OutputType { get; set; } = TypeAllOutput;
    public uint SuccessCount { get; set; }
    public IReadOnlyList<CommandOutputMessage> Messages { get; set; } = [];

    public Span<byte> Encode()
    {
        var writer = new BinaryStream();
        writer.WriteUnsignedVarInt(Id);
        Origin.Write(ref writer);
        writer.WriteVarString(OutputType);
        writer.WriteUInt(SuccessCount, BinaryStream.Endianess.Little);
        writer.WriteUnsignedVarInt(Messages.Count);
        foreach (var message in Messages)
        {
            writer.WriteVarString(message.MessageId);
            writer.WriteBool(message.Success);
            writer.WriteUnsignedVarInt(message.Parameters.Count);
            foreach (var parameter in message.Parameters)
                writer.WriteVarString(parameter);
        }
        writer.WriteBool(false); // data: absent
        return writer.GetBufferDisposing();
    }
}

/// <summary>One output line: a translation key or plain text, whether it reports success, and its parameters.</summary>
readonly record struct CommandOutputMessage(string MessageId, bool Success, IReadOnlyList<string> Parameters);
