using System.ComponentModel;
using System.IO.Compression;
using System.Text.Json.Nodes;
using Spectre.Console;
using Spectre.Console.Cli;
using Zenith.Nbt;

namespace Zenith.BedrockData.Commands;

/// <summary>
/// Replaces named block families in <c>block_palette.nbt</c> with the states of a reference palette (ADR §185): the classic block
/// states live only in the BDS executable, so a family whose states changed between game versions is taken from a reference
/// state list and every state's network id is computed here, as the client computes it: FNV-1a 32 over the little-endian NBT of
/// <c>{name, states}</c> with the state keys sorted. The result is verified against hashes a real BDS sent (tests and the
/// <c>catalogs</c> command), not trusted because it came from the reference.
/// </summary>
internal sealed class UpdateBlockStatesCommand : Command<UpdateBlockStatesCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "<palette>")]
        [Description("block_palette.nbt to update in place (gzip, big-endian NBT).")]
        public required string Palette { get; init; }

        [CommandArgument(1, "<reference>")]
        [Description("Reference state list: back-to-back network NBT compounds {name, states, version} (Dragonfly's block_states.nbt).")]
        public required string Reference { get; init; }

        [CommandOption("--names <NAMES>")]
        [Description("Comma-separated block identifiers whose states are replaced (or added when the palette has none).")]
        public required string Names { get; init; }
    }

    public override int Execute(CommandContext context, Settings s)
    {
        var names = s.Names.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet(StringComparer.Ordinal);
        var ours = ReadPalette(s.Palette);
        var reference = NbtCodec.DecodeAll(File.ReadAllBytes(s.Reference), NbtEncoding.Network)
            .Select(r => r.Tag.AsCompound())
            .Where(c => names.Contains(c["name"].AsString()))
            .ToList();
        var missing = names.Where(n => reference.All(c => c["name"].AsString() != n)).ToList();
        if (missing.Count > 0)
        {
            AnsiConsole.MarkupLineInterpolated(System.Globalization.CultureInfo.InvariantCulture, $"[red]not in the reference:[/] {string.Join(", ", missing)}");
            return 1;
        }

        var result = new List<(string Name, NbtCompound States, int Hash)>();
        var inserted = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in ours)
        {
            if (!names.Contains(entry.Name)) { result.Add(entry); continue; }
            if (!inserted.Add(entry.Name)) continue; // the family is written once, where it first appeared
            result.AddRange(FamilyFromReference(reference, entry.Name));
        }
        foreach (var name in names.Order(StringComparer.Ordinal).Where(n => !inserted.Contains(n)))
            result.AddRange(FamilyFromReference(reference, name));

        var duplicates = result.GroupBy(e => e.Hash).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
        if (duplicates.Count > 0) throw new InvalidDataException($"{duplicates.Count} network hashes collide in the updated palette.");

        var blocks = new JsonArray(result.Select(e => (JsonNode)new JsonObject
        {
            ["network_id"] = e.Hash,
            ["name"] = e.Name,
            ["states"] = StatesJson(e.States)
        }).ToArray());
        File.WriteAllBytes(s.Palette, BlockPaletteWriter.Write(blocks));
        AnsiConsole.MarkupLineInterpolated(System.Globalization.CultureInfo.InvariantCulture,
            $"block states: {ours.Count} -> {result.Count} ({string.Join(", ", names.Order(StringComparer.Ordinal))})");
        return 0;
    }

    private static IEnumerable<(string Name, NbtCompound States, int Hash)> FamilyFromReference(List<NbtCompound> reference, string name) =>
        reference.Where(c => c["name"].AsString() == name).Select(c =>
        {
            var states = c.TryGetCompound("states", out var st) ? st : new NbtCompound();
            return (name, states, NetworkHash(name, states));
        });

    /// <summary>The client's block network id: FNV-1a 32 over LE NBT <c>{name, states}</c>, state keys sorted ordinally.</summary>
    internal static int NetworkHash(string name, NbtCompound states)
    {
        var sorted = new NbtCompound();
        foreach (var (key, value) in states.Entries.OrderBy(e => e.Key, StringComparer.Ordinal)) sorted.Set(key, value);
        var root = new NbtCompound().SetString("name", name).SetCompound("states", sorted);
        var bytes = NbtCodec.Encode(new NbtNamedTag("", NbtTag.Compound(root)), NbtEncoding.LittleEndian);
        var hash = 0x811c9dc5u;
        foreach (var b in bytes) hash = (hash ^ b) * 0x01000193u;
        return unchecked((int)hash);
    }

    private static List<(string Name, NbtCompound States, int Hash)> ReadPalette(string path)
    {
        using var file = File.OpenRead(path);
        using var gz = new GZipStream(file, CompressionMode.Decompress);
        using var raw = new MemoryStream();
        gz.CopyTo(raw);
        var root = NbtCodec.Decode(raw.ToArray(), NbtEncoding.BigEndian).Root.Tag.AsCompound();
        return root["blocks"].AsList().Items.Select(t =>
        {
            var e = t.AsCompound();
            return (e["name"].AsString(), e.TryGetCompound("states", out var st) ? st : new NbtCompound(), e["network_id"].AsInt());
        }).ToList();
    }

    private static JsonObject StatesJson(NbtCompound states)
    {
        var json = new JsonObject();
        foreach (var (key, tag) in states.Entries)
        {
            json[key] = tag.Type switch
            {
                NbtType.Byte => new JsonObject { ["type"] = "byte", ["value"] = (int)tag.AsByte() },
                NbtType.Int => new JsonObject { ["type"] = "int", ["value"] = tag.AsInt() },
                NbtType.String => new JsonObject { ["type"] = "string", ["value"] = tag.AsString() },
                _ => throw new InvalidDataException($"Unsupported block state type {tag.Type} for {key}.")
            };
        }
        return json;
    }
}
