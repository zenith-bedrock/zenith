using System.ComponentModel;
using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Spectre.Console;
using Spectre.Console.Cli;
using Zenith.BedrockData.Recipes;

namespace Zenith.BedrockData.Commands;

/// <summary>
/// Builds <c>data/furnace_recipes.json</c> from the <c>minecraft:recipe_furnace</c> files of a stock BDS install's behaviour packs
/// (ADR §188): for each input item, what it smelts into and in which of the furnace, the blast furnace and the smoker. Campfire-only and
/// <c>deprecated</c> recipes are left out (no campfire exists here; deprecated ones are not offered by BDS). Legacy spellings resolve
/// through the recipe alias table; a name the item registry does not have fails the run.
/// </summary>
internal sealed class FurnaceRecipesCommand : Command<FurnaceRecipesCommand.Settings>
{
    public const string File = "furnace_recipes.json";
    private static readonly string[] Stations = ["furnace", "blast_furnace", "smoker"];

    public sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "<bds-root>")]
        public required string BdsRoot { get; init; }

        [CommandArgument(1, "<item-registry>")]
        [Description("Decoded ItemRegistry (bds-reference/out/item_registry.json): the names that exist.")]
        public required string ItemRegistry { get; init; }

        [CommandArgument(2, "<data>")]
        public required string Data { get; init; }
    }

    public override int Execute(CommandContext context, Settings s)
    {
        var registry = JsonNode.Parse(System.IO.File.ReadAllText(s.ItemRegistry))!["itemstates"]!.AsArray()
            .Select(i => (string)i!["name"]!).ToHashSet(StringComparer.Ordinal);
        var options = new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
        var rows = new SortedDictionary<string, (string Output, int Count, SortedSet<string> Tags)>(StringComparer.Ordinal);
        var skipped = 0;
        var missing = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var (name, (_, data)) in BdsPack.LoadCategory(s.BdsRoot, "recipes").OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            JsonNode? root;
            try { root = JsonNode.Parse(data, documentOptions: options); } catch (JsonException) { continue; }
            if (root?["minecraft:recipe_furnace"] is not JsonObject recipe) continue;
            var tags = recipe["tags"]!.AsArray().Select(t => (string)t!).ToList();
            var stations = tags.Intersect(Stations).ToList();
            if (stations.Count == 0 || tags.Contains("deprecated")) { skipped++; continue; }

            // An input may be an item tag ({"tag": ...}); its key is "#" + the tag and the row names it as input_tag.
            var input = recipe["input"] is JsonObject { } tagged && tagged["tag"] is { } inputTag ? "#" + (string)inputTag! : Item(recipe["input"]!, out _);
            var inputData = recipe["input"] is JsonObject { } withData && withData["item"] is not null ? (int?)withData["data"] ?? 0 : 0;
            var output = Item(recipe["output"]!, out var outputData);
            var count = recipe["output"] is JsonObject o && o["count"] is { } c ? (int)c : 1;
            if (inputData != 0 || outputData != 0)
                throw new InvalidDataException($"{name}: a furnace recipe with a data value ({input}:{inputData} -> {output}:{outputData}) is not modelled.");
            var unknown = new[] { input, output }.Where(item => !item.StartsWith('#') && !registry.Contains(item)).ToList();
            if (unknown.Count > 0) { missing.UnionWith(unknown.Select(u => $"{u} ({name})")); continue; }

            if (rows.TryGetValue(input, out var existing))
            {
                if (existing.Output != output || existing.Count != count)
                    throw new InvalidDataException($"{name}: {input} smelts into {existing.Output} in one recipe and {output} in another.");
                existing.Tags.UnionWith(stations);
            }
            else rows[input] = (output, count, new SortedSet<string>(stations, StringComparer.Ordinal));
        }

        if (missing.Count > 0)
            throw new InvalidDataException("Names the item registry does not have (add the legacy spelling to RecipeTables.Aliases): " + string.Join(", ", missing));

        var compact = new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
        var text = new StringBuilder("{\n");
        text.Append("  \"note\": ").Append(JsonSerializer.Serialize(
            "What each item smelts into, and in which of the furnace, blast furnace and smoker, from the minecraft:recipe_furnace files of the " +
            "BDS 1.26.63.1 behaviour packs (campfire-only and deprecated recipes left out). Built by `bedrock-data furnace-recipes` (ADR 188).", compact)).Append(",\n");
        text.Append("  \"recipes\": [\n");
        var i = 0;
        foreach (var (input, (output, count, tags)) in rows)
        {
            var row = input.StartsWith('#')
                ? new JsonObject { ["input_tag"] = input[1..], ["output"] = output }
                : new JsonObject { ["input"] = input, ["output"] = output };
            if (count != 1) row["count"] = count;
            row["stations"] = new JsonArray(tags.Select(t => (JsonNode)t).ToArray());
            text.Append("    ").Append(row.ToJsonString(compact)).Append(++i < rows.Count ? ",\n" : "\n");
        }
        text.Append("  ]\n}\n");
        System.IO.File.WriteAllText(Path.Combine(s.Data, File), text.ToString());
        AnsiConsole.MarkupLineInterpolated(CultureInfo.InvariantCulture, $"{rows.Count} furnace recipes ({skipped} campfire-only or deprecated left out).");
        return 0;
    }

    /// <summary>An item named as "name", "name:data" or {"item", "data"}, with legacy spellings resolved.</summary>
    private static string Item(JsonNode node, out int data)
    {
        string name;
        data = 0;
        if (node is JsonObject o)
        {
            name = (string)o["item"]!;
            data = (int?)o["data"] ?? 0;
        }
        else name = (string)node!;

        if (RecipeTables.Aliases.TryGetValue(name, out var alias)) return alias;
        var parts = name.Split(':');
        if (parts.Length == 3)
        {
            data = int.Parse(parts[2], CultureInfo.InvariantCulture);
            name = parts[0] + ":" + parts[1];
        }
        // The legacy dye item: its data value is the dye, in Bedrock's colour order (2 is green dye).
        if (name == "minecraft:dye" && data is >= 0 && data < RecipeTables.Dyes.Length)
        {
            name = "minecraft:" + RecipeTables.Dyes[data];
            data = 0;
        }
        return RecipeTables.Aliases.TryGetValue(name, out alias) ? alias : name;
    }
}
