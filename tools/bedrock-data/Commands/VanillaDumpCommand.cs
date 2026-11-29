using System.ComponentModel;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Zenith.BedrockData.Commands;

/// <summary>
/// Turns the lines the <c>bds-dump</c> behaviour pack printed on a stock BDS into <c>data/vanilla_items.json</c> and
/// <c>data/vanilla_blocks.json</c> (ADR §186). Only facts BDS reported are written: item tags, stack size and durability; block tags,
/// which sampled tools got loot, and whether the block fell when set in mid-air. Interpreting them (tool tiers, harvest rules) is the
/// server's job, so the files stay a record of what BDS said.
/// </summary>
internal sealed class VanillaDumpCommand : Command<VanillaDumpCommand.Settings>
{
    public const string ItemsFile = "vanilla_items.json";
    public const string BlocksFile = "vanilla_blocks.json";
    private const string Prefix = "ZDUMP|";

    public sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "<dump>")]
        [Description("The ZDUMP lines of a BDS run with tools/bedrock-data/bds-dump installed (bds-reference/out/vanilla_dump.txt).")]
        public required string Dump { get; init; }

        [CommandArgument(1, "<data>")]
        [Description("src/zenith/data")]
        public required string Data { get; init; }
    }

    public override int Execute(CommandContext context, Settings s)
    {
        var items = new SortedDictionary<string, JsonObject>(StringComparer.Ordinal);
        var blocks = new SortedDictionary<string, JsonObject>(StringComparer.Ordinal);
        var enchantments = new SortedDictionary<string, int>(StringComparer.Ordinal);
        JsonObject? end = null;
        JsonArray? falling = null;
        foreach (var line in File.ReadLines(s.Dump, Encoding.UTF8))
        {
            if (!line.StartsWith(Prefix, StringComparison.Ordinal)) continue;
            var rest = line[Prefix.Length..];
            var bar = rest.IndexOf('|', StringComparison.Ordinal);
            var kind = rest[..bar];
            var value = JsonNode.Parse(rest[(bar + 1)..])!;
            switch (kind)
            {
                case "item": items.Add((string)value["name"]!, Item(value.AsObject())); break;
                case "enchantment": enchantments.Add((string)value["name"]!, (int)value["max_level"]!); break;
                case "block": blocks.Add((string)value["name"]!, Block(value.AsObject())); break;
                case "gravity": falling = value["falling"]!.AsArray(); break;
                case "end": end = value.AsObject(); break;
                case "error": throw new InvalidDataException("The dump failed in BDS: " + value);
                case "gravity_error": throw new InvalidDataException("The gravity probe could not place a block, so its list is incomplete: " + value);
            }
        }

        if (end is null || falling is null) throw new InvalidDataException("The dump has no end marker: BDS stopped before it finished.");
        if (enchantments.Count == 0) throw new InvalidDataException("The dump lists no enchantments: it was made by an older dump pack.");
        foreach (var (name, row) in items)
            if (row["enchantments"] is JsonArray accepted)
                foreach (var e in accepted)
                    if (!enchantments.ContainsKey((string)e!))
                        throw new InvalidDataException($"{name} accepts '{e}', which is not a dumped enchantment.");
        foreach (var name in falling.Select(n => (string)n!))
            blocks[name]["falls"] = true;

        var sha = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(s.Dump)));
        var sampled = new JsonArray("hand");
        foreach (var tool in end["tools"]!.AsArray()) sampled.Add((string)tool!);

        Write(Path.Combine(s.Data, ItemsFile), new JsonObject
        {
            ["note"] = "Every item type a stock BDS 1.26.63.1 registers, as its @minecraft/server script API reports it (ADR 186, 189): tags, " +
                       "max stack size (omitted when 64), max durability (omitted when it has none) and the enchantments it accepts (BDS's " +
                       "canAddEnchantment at level 1; omitted when none); `enchantments`, every enchantment with its max level. Built by " +
                       "`bedrock-data vanilla-dump`.",
            ["dump_sha256"] = sha,
            ["enchantments"] = new JsonObject(enchantments.Select(e => KeyValuePair.Create(e.Key, (JsonNode?)e.Value))),
        }, "items", items);
        Write(Path.Combine(s.Data, BlocksFile), new JsonObject
        {
            ["note"] = "Every block type a stock BDS 1.26.63.1 registers (ADR 186): its tags; `loot_with`, the sampled tools whose loot was not " +
                       $"empty in at least one of {end["loot_samples"]} rolls ({end["hand_samples"]} for the bare hand); `falls`, when BDS turned it " +
                       "into a falling block after it was set in mid-air; `loot_error`, when BDS could not roll its loot; `water`, how it meets " +
                       "water (ADR 189): `holds` (it can hold water: waterlogging), `breaks` (flowing water destroys it), `blocks` (it stops " +
                       "the flow), `drops` (water flowing in spawns its loot). Built by `bedrock-data vanilla-dump`.",
            ["dump_sha256"] = sha,
            ["sampled_tools"] = sampled,
        }, "blocks", blocks);
        AnsiConsole.MarkupLineInterpolated(CultureInfo.InvariantCulture,
            $"{items.Count} items, {blocks.Count} blocks ({falling.Count} fall). Run `bedrock-data manifest` next.");
        return 0;
    }

    private static readonly (string Field, string Flag)[] WaterFlags =
        [("can_contain", "holds"), ("destroyed_by_spread", "breaks"), ("blocking", "blocks"), ("spread_causes_spawn", "drops")];

    private static JsonObject Item(JsonObject dumped)
    {
        if (dumped["error"] is { } error) throw new InvalidDataException($"BDS could not build {dumped["name"]}: {error}");
        var row = new JsonObject();
        var tags = dumped["tags"]!.AsArray();
        if (tags.Count > 0) row["tags"] = tags.DeepClone();
        if ((int)dumped["max_stack"]! != 64) row["max_stack"] = (int)dumped["max_stack"]!;
        if (dumped["max_durability"] is { } durability) row["max_durability"] = (int)durability;
        if (dumped["enchantments"] is JsonArray accepted && accepted.Count > 0) row["enchantments"] = accepted.DeepClone();
        return row;
    }

    private static JsonObject Block(JsonObject dumped)
    {
        if (dumped["error"] is { } error) throw new InvalidDataException($"BDS could not resolve {dumped["name"]}: {error}");
        var row = new JsonObject();
        var tags = dumped["tags"]!.AsArray();
        if (tags.Count > 0) row["tags"] = tags.DeepClone();
        var lootWith = new JsonArray();
        var failed = false;
        foreach (var (tool, result) in dumped["drops"]!.AsObject())
        {
            if (result!["error"] is not null) { failed = true; continue; }
            if ((int)result["hits"]! > 0) lootWith.Add(tool);
        }
        if (failed) row["loot_error"] = true;
        else row["loot_with"] = lootWith;

        var water = new JsonArray();
        foreach (var (field, flag) in WaterFlags)
        {
            var value = dumped["water"]?[field] ?? throw new InvalidDataException($"{dumped["name"]} has no water fact '{field}': an older dump pack.");
            if (value.GetValueKind() != System.Text.Json.JsonValueKind.True && value.GetValueKind() != System.Text.Json.JsonValueKind.False)
                throw new InvalidDataException($"BDS could not answer '{field}' for {dumped["name"]}: {value}");
            if ((bool)value) water.Add(flag);
        }
        if (water.Count > 0) row["water"] = water;
        return row;
    }

    /// <summary>The header fields, then one row per line (sorted by name), so a refresh diffs row by row.</summary>
    private static void Write(string path, JsonObject header, string rowsKey, SortedDictionary<string, JsonObject> rows)
    {
        var compact = new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
        var text = new StringBuilder("{\n");
        foreach (var (key, value) in header)
            text.Append("  ").Append(JsonSerializer.Serialize(key, compact)).Append(": ").Append(value!.ToJsonString(compact)).Append(",\n");
        text.Append("  ").Append(JsonSerializer.Serialize(rowsKey, compact)).Append(": {\n");
        var i = 0;
        foreach (var (name, row) in rows)
            text.Append("    ").Append(JsonSerializer.Serialize(name, compact)).Append(": ").Append(row.ToJsonString(compact))
                .Append(++i < rows.Count ? ",\n" : "\n");
        text.Append("  }\n}\n");
        File.WriteAllText(path, text.ToString());
    }
}
