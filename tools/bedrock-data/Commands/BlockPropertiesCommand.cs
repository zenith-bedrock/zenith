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
/// Rebuilds <c>data/block_properties.json</c> (ADR §186): hardness, blast resistance and light emission for every block type of a
/// minecraft-data Bedrock <c>blocks.json</c>, which lists exactly the block types BDS registers. BDS does not expose these numbers to
/// scripts. Flammability and flame encouragement are not in that dataset either; they come from a frozen PocketMine-derived fire table
/// (<c>tools/bedrock-data/reference/pocketmine_block_fire.json</c>), and the blocks it does not list are counted.
/// </summary>
internal sealed class BlockPropertiesCommand : Command<BlockPropertiesCommand.Settings>
{
    public const string File = "block_properties.json";

    public sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "<blocks>")]
        [Description("minecraft-data data/bedrock/<version>/blocks.json")]
        public required string Blocks { get; init; }

        [CommandArgument(1, "<data>")]
        [Description("src/zenith/data")]
        public required string Data { get; init; }

        [CommandOption("--fire <PATH>")]
        [Description("The frozen fire table (tools/bedrock-data/reference/pocketmine_block_fire.json).")]
        [DefaultValue("tools/bedrock-data/reference/pocketmine_block_fire.json")]
        public string Fire { get; init; } = "tools/bedrock-data/reference/pocketmine_block_fire.json";

        [CommandOption("--source <TEXT>")]
        [Description("Name, version and licence of the dataset, recorded in the file.")]
        public required string Source { get; init; }
    }

    public override int Execute(CommandContext context, Settings s)
    {
        var path = Path.Combine(s.Data, File);
        var fire = JsonNode.Parse(System.IO.File.ReadAllText(s.Fire))!["blocks"]!.AsObject();
        var bytes = System.IO.File.ReadAllBytes(s.Blocks);
        var rows = new SortedDictionary<string, double[]>(StringComparer.Ordinal);
        var withoutFire = new List<string>();
        foreach (var block in JsonNode.Parse(bytes)!.AsArray())
        {
            var name = "minecraft:" + (string)block!["name"]!;
            var hardness = (double?)block["hardness"] ?? throw new InvalidDataException($"{name} has no hardness.");
            var resistance = (double?)block["resistance"] ?? throw new InvalidDataException($"{name} has no blast resistance.");
            var light = (double?)block["emitLight"] ?? 0;
            double flammability = 0, encouragement = 0;
            if (fire[name] is JsonArray known) { flammability = (double)known[0]!; encouragement = (double)known[1]!; }
            else withoutFire.Add(name);
            if (!rows.TryAdd(name, [hardness, resistance, light, flammability, encouragement]))
                throw new InvalidDataException($"{name} is listed twice.");
        }

        var compact = new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
        var note = "Per-block physical properties keyed by block name. Columns: hardness (-1 = unbreakable), blastResistance, brightness " +
                   "(light emission 0-15), flammability, flameEncouragement. Hardness, blast resistance and light: " + s.Source + ". Fire " +
                   $"columns: the frozen PocketMine-derived fire table (LGPL-3.0); 0 for the {withoutFire.Count} blocks it lacks. Built by `bedrock-data block-properties` (ADR 186).";
        var text = new StringBuilder("{\n");
        text.Append("  \"note\": ").Append(JsonSerializer.Serialize(note, compact)).Append(",\n");
        text.Append("  \"source_sha256\": \"").Append(Convert.ToHexStringLower(SHA256.HashData(bytes))).Append("\",\n");
        text.Append("  \"columns\": [\"hardness\", \"blastResistance\", \"brightness\", \"flammability\", \"flameEncouragement\"],\n");
        text.Append("  \"blocks\": {\n");
        var i = 0;
        foreach (var (name, row) in rows)
            text.Append("    ").Append(JsonSerializer.Serialize(name, compact)).Append(": [")
                .Append(string.Join(", ", row.Select(v => v.ToString("R", CultureInfo.InvariantCulture))))
                .Append(++i < rows.Count ? "],\n" : "]\n");
        text.Append("  }\n}\n");
        System.IO.File.WriteAllText(path, text.ToString());
        AnsiConsole.MarkupLineInterpolated(CultureInfo.InvariantCulture,
            $"{rows.Count} blocks; {withoutFire.Count} have no fire values in the frozen table. Run `bedrock-data manifest` next.");
        return 0;
    }
}
