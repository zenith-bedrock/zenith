using System.IO.Compression;
using System.Text.Json.Nodes;
using Zenith.Nbt;

namespace Zenith.BedrockData;

/// <summary>
/// Writes the embedded <c>block_palette.nbt</c>: gzip'd BIG-endian NBT <c>{blocks: [{network_id, name, states}]}</c>
/// with zero gzip mtime so an unchanged export reproduces the same bytes. The NBT is written by <c>Zenith.Nbt</c>, the codec the server
/// reads it with; the tool has no encoder of its own.
/// </summary>
internal static class BlockPaletteWriter
{
    public static byte[] Write(JsonArray blocks)
    {
        var list = new NbtList(NbtType.Compound);
        foreach (var node in blocks)
        {
            var block = node!.AsObject();
            var entry = new NbtCompound();
            entry.Set("network_id", NbtTag.Int((int)block["network_id"]!));
            entry.Set("name", NbtTag.String((string)block["name"]!));
            entry.Set("states", NbtTag.Compound(States(block["states"]!.AsObject())));
            list.Add(NbtTag.Compound(entry));
        }

        var root = new NbtCompound();
        root.Set("blocks", NbtTag.List(list));
        var raw = NbtCodec.Encode(new NbtNamedTag("", NbtTag.Compound(root)), NbtEncoding.BigEndian);

        using var gz = new MemoryStream();
        using (var z = new GZipStream(gz, CompressionLevel.SmallestSize, leaveOpen: true)) z.Write(raw);
        return gz.ToArray();
    }

    private static NbtCompound States(JsonObject states)
    {
        var compound = new NbtCompound();
        foreach (var (name, state) in states)
        {
            var type = (string)state!["type"]!;
            var value = state["value"]!;
            compound.Set(name, type switch
            {
                "byte" => NbtTag.Byte(unchecked((sbyte)(int)value)),
                "int" => NbtTag.Int((int)value),
                "string" => NbtTag.String((string)value!),
                _ => throw new InvalidDataException($"Unsupported block state type: {type}"),
            });
        }

        return compound;
    }
}
