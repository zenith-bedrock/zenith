using System.ComponentModel;
using System.Security.Cryptography;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Zenith.BedrockData.Commands;

/// <summary>
/// Copies the join-time packets a stock BDS sends that are pure static data (entity identifiers, voxel shapes, trim data,
/// camera presets, the default game rules, ...) from a raw capture (<c>bds-reference/capture</c> index.json + one payload file per packet) into
/// the embedded assets, with a manifest that records the BDS version they came from. Nothing dynamic is imported: what
/// depends on the player or the world (player list, chunks, inventories, recipes unlocked) is not in the allow-list.
/// </summary>
internal sealed class JoinStaticCommand : Command<JoinStaticCommand.Settings>
{
    /// <summary>
    /// Captured packets the server decodes into a model at load. Every other vanilla join packet is a typed model built by
    /// <c>join-data</c> (ADR 185); nothing imported here is replayed as bytes.
    /// </summary>
    internal static readonly string[] Allowed =
    [
        "game_rules_changed",
        "sync_world_clocks",
        "unlocked_recipes",
    ];

    public sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "<capture>")]
        [Description("Directory with index.json and the payload .bin files (one per captured packet, header stripped).")]
        public required string Capture { get; init; }

        [CommandArgument(1, "<output>")]
        [Description("Directory that receives join_static/*.bin and join_static.json.")]
        public required string Output { get; init; }

        [CommandOption("--bedrock-version <VERSION>")]
        public required string BedrockVersion { get; init; }

        [CommandOption("--protocol <PROTOCOL>")]
        public required int Protocol { get; init; }
    }

    public override int Execute(CommandContext context, Settings s)
    {
        var index = JsonNode.Parse(File.ReadAllText(Path.Combine(s.Capture, "index.json")))!.AsArray();
        var dir = Path.Combine(s.Output, "join_static");
        Directory.CreateDirectory(dir);
        foreach (var old in Directory.GetFiles(dir, "*.bin")) File.Delete(old);

        var entries = new JsonArray();
        var order = 0;
        foreach (var packet in index)
        {
            var name = (string)packet!["name"]!;
            if (Array.IndexOf(Allowed, name) < 0) continue;

            var bytes = File.ReadAllBytes(Path.Combine(s.Capture, (string)packet["file"]!));
            if (bytes.Length != (int)packet["bytes"]!)
                throw new InvalidDataException($"{name}: capture index says {(int)packet["bytes"]!} bytes, file has {bytes.Length}.");

            var file = $"{order:D2}_{name}.bin";
            File.WriteAllBytes(Path.Combine(dir, file), bytes);
            entries.Add(new JsonObject
            {
                ["order"] = order,
                ["name"] = name,
                ["id"] = (int)packet["id"]!,
                ["file"] = file,
                ["bytes"] = bytes.Length,
                ["sha256"] = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(),
            });
            order++;
        }

        foreach (var wanted in Allowed)
            if (!entries.Any(e => (string)e!["name"]! == wanted))
                throw new InvalidDataException($"The capture has no '{wanted}' packet.");

        var manifest = new JsonObject
        {
            ["note"] = "Captured packets Zenith decodes into a model at load (world clocks, default game rules, the recipes BDS unlocks for a new " +
                       "player). Nothing here is replayed as bytes: every other join packet is a typed model in data/join (ADR 185).",
            ["source"] = "stock BDS join capture",
            ["bedrock_version"] = s.BedrockVersion,
            ["protocol"] = s.Protocol,
            ["packets"] = entries,
        };
        File.WriteAllText(Path.Combine(s.Output, "join_static.json"), manifest.ToJsonString(new JsonSerializerOptions
        {
            WriteIndented = true,
            NewLine = "\n",
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        }) + "\n");

        AnsiConsole.MarkupLine($"[green]{entries.Count}[/] static join packets from BDS {Markup.Escape(s.BedrockVersion)} (protocol {s.Protocol}).");
        return 0;
    }
}
