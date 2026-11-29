using System.ComponentModel;
using System.IO.Compression;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Spectre.Console;
using Spectre.Console.Cli;
using Zenith.Binary;
using Zenith.Nbt;

namespace Zenith.BedrockData.Commands;

/// <summary>
/// Builds <c>item_palette.json</c> and <c>creative_items.json</c> from the ItemRegistry and CreativeContent packets a stock BDS sent
/// (ADR §185), decoded here with the same binary and NBT readers the server uses, so nothing depends on a third-party decoder.
/// Item component definitions are kept as the exact network NBT bytes BDS sent. Creative block items are written with their block
/// state from <c>block_palette.nbt</c>, looked up by the network hash BDS sent; a hash the palette does not have fails the command,
/// which is how the 1.26.52 block palette is verified against the 2225 creative catalog.
/// </summary>
internal sealed class CatalogsCommand : Command<CatalogsCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "<capture>")]
        [Description("Directory with index.json and one payload .bin per captured packet (header stripped), e.g. bds-reference/out/join.")]
        public required string Capture { get; init; }

        [CommandArgument(1, "<data>")]
        [Description("src/zenith/data: reads block_palette.nbt, writes item_palette.json and creative_items.json.")]
        public required string Data { get; init; }
    }

    public override int Execute(CommandContext context, Settings s)
    {
        var index = JsonNode.Parse(File.ReadAllText(Path.Combine(s.Capture, "index.json")))!.AsArray();
        byte[] Payload(string name) => File.ReadAllBytes(Path.Combine(s.Capture,
            index.Single(e => (string)e!["name"]! == name)!["file"]!.GetValue<string>()));

        var items = DecodeItemRegistry(Payload("item_registry"));
        var nameById = items.ToDictionary(i => (int)i.Id, i => i.Name);
        var blocks = ReadBlockPalette(Path.Combine(s.Data, "block_palette.nbt"));

        var palette = new JsonObject
        {
            ["note"] = "Decoded from the ItemRegistry packet a stock BDS sent (see manifest.json). component_nbt_b64 is the network NBT BDS sent, byte for byte.",
            ["items"] = new JsonArray(items.Select(i =>
            {
                var entry = new JsonObject { ["name"] = i.Name, ["id"] = i.Id, ["version"] = i.Version, ["component_based"] = i.ComponentBased };
                if (!i.ComponentsEmpty) entry["component_nbt_b64"] = Convert.ToBase64String(i.Components);
                return (JsonNode)entry;
            }).ToArray())
        };

        var (groups, creative) = DecodeCreativeContent(Payload("creative_content"));
        var missing = new SortedSet<string>(StringComparer.Ordinal);
        JsonObject Identity(Stack stack)
        {
            if (stack.NetworkId == 0) return new JsonObject { ["id"] = "minecraft:empty" };
            var o = new JsonObject { ["id"] = nameById[stack.NetworkId] };
            if (stack.BlockRuntimeId != 0)
            {
                if (blocks.TryGetValue(stack.BlockRuntimeId, out var state)) o["block_state_b64"] = state;
                else missing.Add($"{nameById[stack.NetworkId]} (block hash {stack.BlockRuntimeId})");
            }
            if (stack.Meta != 0) o["damage"] = stack.Meta;
            if (stack.Nbt is not null) o["nbt_b64"] = Convert.ToBase64String(stack.Nbt);
            return o;
        }

        var creativeJson = new JsonObject
        {
            ["note"] = "Decoded from the CreativeContent packet a stock BDS sent (see manifest.json), in BDS order; net_id is the creative id BDS assigned.",
            ["groups"] = new JsonArray(groups.Select(g =>
            {
                var o = new JsonObject { ["creative_category"] = g.Category, ["name"] = g.Name, ["icon"] = Identity(g.Icon) };
                return (JsonNode)o;
            }).ToArray()),
            ["items"] = new JsonArray(creative.Select(c =>
            {
                var o = Identity(c.Stack);
                o["net_id"] = c.NetId;
                o["group_index"] = c.Group;
                return (JsonNode)o;
            }).ToArray())
        };

        if (missing.Count > 0)
        {
            foreach (var m in missing) AnsiConsole.MarkupLineInterpolated(System.Globalization.CultureInfo.InvariantCulture, $"[red]creative block state not in block_palette.nbt:[/] {m}");
            return 1;
        }

        var options = new JsonSerializerOptions { WriteIndented = true, NewLine = "\n", Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
        File.WriteAllText(Path.Combine(s.Data, "item_palette.json"), palette.ToJsonString(options) + "\n");
        File.WriteAllText(Path.Combine(s.Data, "creative_items.json"), creativeJson.ToJsonString(options) + "\n");
        AnsiConsole.MarkupLineInterpolated(System.Globalization.CultureInfo.InvariantCulture, $"items: {items.Count}, creative groups: {groups.Count}, creative items: {creative.Count}");
        return 0;
    }

    internal sealed record Item(string Name, short Id, bool ComponentBased, int Version, byte[] Components, bool ComponentsEmpty);
    internal sealed record Stack(int NetworkId, int Count, int Meta, int BlockRuntimeId, byte[]? Nbt);
    internal sealed record Group(int Category, string Name, Stack Icon);
    internal sealed record CreativeEntry(int NetId, Stack Stack, int Group);

    internal static List<Item> DecodeItemRegistry(byte[] body)
    {
        var empty = NbtCodec.Encode(new NbtNamedTag("", NbtTag.Compound(new NbtCompound())), NbtEncoding.Network);
        var stream = new BinaryStream(body);
        var count = stream.ReadUnsignedVarInt();
        var items = new List<Item>(count);
        for (var i = 0; i < count; i++)
        {
            var name = stream.ReadVarString();
            var id = stream.ReadShort(BinaryStream.Endianess.Little);
            var componentBased = stream.ReadBool();
            var version = stream.ReadVarInt();
            var rest = stream.Buffer.AsSpan(stream.Offset, stream.Length - stream.Offset);
            var nbt = NbtCodec.Decode(rest, NbtEncoding.Network);
            var bytes = rest[..nbt.BytesConsumed].ToArray();
            stream.Offset += nbt.BytesConsumed;
            items.Add(new Item(name, id, componentBased, version, bytes, bytes.AsSpan().SequenceEqual(empty)));
        }
        if (stream.Offset != stream.Length) throw new InvalidDataException($"ItemRegistry has {stream.Length - stream.Offset} trailing bytes.");
        return items;
    }

    internal static (List<Group> Groups, List<CreativeEntry> Items) DecodeCreativeContent(byte[] body)
    {
        var stream = new BinaryStream(body);
        var groupCount = stream.ReadUnsignedVarInt();
        var groups = new List<Group>(groupCount);
        for (var i = 0; i < groupCount; i++)
        {
            var category = stream.ReadByte();
            var name = stream.ReadVarString();
            groups.Add(new Group(category, name, ReadStack(ref stream)));
        }

        var itemCount = stream.ReadUnsignedVarInt();
        var items = new List<CreativeEntry>(itemCount);
        for (var i = 0; i < itemCount; i++)
        {
            var netId = stream.ReadUnsignedVarInt();
            var stack = ReadStack(ref stream);
            var group = stream.ReadUnsignedVarInt();
            items.Add(new CreativeEntry(netId, stack, group));
        }
        if (stream.Offset != stream.Length) throw new InvalidDataException($"CreativeContent has {stream.Length - stream.Offset} trailing bytes.");
        return (groups, items);
    }

    /// <summary>The ItemStack shape (no stack network id): varint id, u16 count, varuint meta, varint block hash, extra blob.</summary>
    private static Stack ReadStack(ref BinaryStream stream)
    {
        var networkId = stream.ReadVarInt();
        var count = stream.ReadUShort(BinaryStream.Endianess.Little);
        var meta = stream.ReadUnsignedVarInt();
        var blockRuntimeId = stream.ReadVarInt();
        var extraLength = stream.ReadUnsignedVarInt();
        var extra = stream.ReadSpan(extraLength).ToArray();
        byte[]? nbt = null;
        if (extra.Length >= 2 && extra[0] == 0xFF && extra[1] == 0xFF)
        {
            if (extra[2] != 1) throw new InvalidDataException($"Unknown item extra NBT version {extra[2]}.");
            var decoded = NbtCodec.Decode(extra.AsSpan(3), NbtEncoding.LittleEndian);
            nbt = extra.AsSpan(3, decoded.BytesConsumed).ToArray();
            var after = 3 + decoded.BytesConsumed;
            if (!extra.AsSpan(after, 8).SequenceEqual(new byte[8]))
                throw new InvalidDataException("Item extra has can_place_on/can_destroy entries, which Zenith does not model.");
        }
        else if (extra.Any(b => b != 0))
        {
            throw new InvalidDataException("Item extra without NBT has non-empty can_place_on/can_destroy entries.");
        }
        return new Stack(networkId, count, meta, blockRuntimeId, nbt);
    }

    /// <summary>block hash → LE NBT {network_id, name, states} as creative_items.json stores a block state.</summary>
    private static Dictionary<int, string> ReadBlockPalette(string path)
    {
        using var file = File.OpenRead(path);
        using var gz = new GZipStream(file, CompressionMode.Decompress);
        using var raw = new MemoryStream();
        gz.CopyTo(raw);
        var root = NbtCodec.Decode(raw.ToArray(), NbtEncoding.BigEndian).Root.Tag.AsCompound();
        var result = new Dictionary<int, string>();
        foreach (var tag in root["blocks"].AsList().Items)
        {
            var entry = tag.AsCompound();
            if (!entry.TryGetInt("network_id", out var hash) || !entry.TryGetString("name", out var name)) continue;
            var states = entry.TryGetCompound("states", out var s) ? s : new NbtCompound();
            var compound = new NbtCompound().SetInt("network_id", hash).SetString("name", name).SetCompound("states", states);
            result.TryAdd(hash, Convert.ToBase64String(NbtCodec.Encode(new NbtNamedTag("", NbtTag.Compound(compound)), NbtEncoding.LittleEndian)));
        }
        return result;
    }
}
