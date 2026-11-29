using System.ComponentModel;
using System.Security.Cryptography;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Zenith.BedrockData.Commands;

/// <summary>
/// Recomputes the sha256 and size of every file listed in <c>src/zenith/data/manifest.json</c> (ADR §185). The source, version and
/// protocol of each entry are written by whoever changes the file; this command only keeps the hashes true. It fails when a data file
/// has no entry or an entry has no file, so a new file cannot reach the server without its provenance.
/// </summary>
internal sealed class ManifestCommand : Command<ManifestCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "<data>")]
        [Description("src/zenith/data")]
        public required string Data { get; init; }
    }

    public override int Execute(CommandContext context, Settings s)
    {
        var path = Path.Combine(s.Data, "manifest.json");
        var manifest = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        var files = manifest["files"]!.AsObject();
        var onDisk = Directory.GetFiles(s.Data, "*", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(s.Data, f).Replace(Path.DirectorySeparatorChar, '/'))
            .Where(f => f != "manifest.json")
            .ToHashSet(StringComparer.Ordinal);

        var problems = new List<string>();
        problems.AddRange(onDisk.Where(f => !files.ContainsKey(f)).Order(StringComparer.Ordinal).Select(f => $"{f} has no manifest entry (add its source)"));
        problems.AddRange(files.Select(f => f.Key).Where(f => !onDisk.Contains(f)).Order(StringComparer.Ordinal).Select(f => $"{f} is listed but missing"));
        if (problems.Count > 0)
        {
            foreach (var p in problems) AnsiConsole.MarkupLineInterpolated(System.Globalization.CultureInfo.InvariantCulture, $"[red]{p}[/]");
            return 1;
        }

        var changed = 0;
        foreach (var (name, node) in files.ToList())
        {
            var entry = node!.AsObject();
            var bytes = File.ReadAllBytes(Path.Combine(s.Data, name));
            var sha = Convert.ToHexStringLower(SHA256.HashData(bytes));
            if ((string?)entry["sha256"] == sha && (long?)entry["bytes"] == bytes.Length) continue;
            entry["sha256"] = sha;
            entry["bytes"] = bytes.Length;
            changed++;
            AnsiConsole.MarkupLineInterpolated(System.Globalization.CultureInfo.InvariantCulture, $"updated {name} (check that its source still describes it)");
        }

        var options = new JsonSerializerOptions { WriteIndented = true, IndentSize = 1, NewLine = "\n", Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
        File.WriteAllText(path, manifest.ToJsonString(options) + "\n");
        AnsiConsole.MarkupLineInterpolated(System.Globalization.CultureInfo.InvariantCulture, $"{files.Count} files, {changed} hashes updated");
        return 0;
    }
}
