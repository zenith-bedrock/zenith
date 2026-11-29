using System.ComponentModel;
using System.Globalization;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Zenith.BedrockData.Commands;

/// <summary>
/// Regenerates every derived file of <c>src/zenith/data</c> from its sources, in one step (ADR §185, §186): the catalogs, join packets and
/// captured join bodies from the BDS join capture, the recipes from the BDS behaviour packs (verified against the CraftingData capture), the furnace recipes from the same packs,
/// the item and block facts from the BDS dump, the block properties from minecraft-data, the pack-owned fields of the mob, loot, spawn
/// and biome tables from the behaviour packs, then the manifest hashes. With <c>--check</c> it
/// writes into a scratch copy and fails when any file differs from the committed one, which proves the committed data is reproducible.
/// Not regenerated here, each for a stated reason: the block palette (an Endstone export plus families from Dragonfly, see
/// <c>update-block-states</c>), the frozen 2193 migration table, <c>block_definitions.json</c> (Zenith's own rules) and the tables the
/// manifest marks hand-authored.
/// </summary>
internal sealed class RefreshCommand : Command<RefreshCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "<reference>")]
        [Description("The bds-reference folder: bds/ (the stock BDS install) and out/ (join capture, item_registry.json, vanilla_dump.txt).")]
        public required string Reference { get; init; }

        [CommandArgument(1, "<data>")]
        [Description("src/zenith/data")]
        public required string Data { get; init; }

        [CommandOption("--minecraft-data <BLOCKS_JSON>")]
        [Description("minecraft-data data/bedrock/1.26.60/blocks.json")]
        public required string MinecraftDataBlocks { get; init; }

        [CommandOption("--minecraft-data-source <TEXT>")]
        [DefaultValue("PrismarineJS/minecraft-data 3.119.0 data/bedrock/1.26.60/blocks.json (MIT)")]
        public string MinecraftDataSource { get; init; } = "PrismarineJS/minecraft-data 3.119.0 data/bedrock/1.26.60/blocks.json (MIT)";

        [CommandOption("--fire <PATH>")]
        [DefaultValue("tools/bedrock-data/reference/pocketmine_block_fire.json")]
        public string Fire { get; init; } = "tools/bedrock-data/reference/pocketmine_block_fire.json";

        [CommandOption("--bedrock-version <VERSION>")]
        [DefaultValue("1.26.63.1")]
        public string BedrockVersion { get; init; } = "1.26.63.1";

        [CommandOption("--protocol <PROTOCOL>")]
        [DefaultValue(2225)]
        public int Protocol { get; init; } = 2225;

        [CommandOption("--check")]
        [Description("Regenerate into a scratch copy and fail when anything differs from the committed files; write nothing.")]
        public bool Check { get; init; }
    }

    public override int Execute(CommandContext context, Settings s)
    {
        var capture = Path.Combine(s.Reference, "out", "join");
        var target = s.Check ? CopyToScratch(s.Data) : s.Data;
        (string Name, Func<int> Run)[] steps =
        [
            ("catalogs", () => new CatalogsCommand().Execute(context, new CatalogsCommand.Settings { Capture = capture, Data = target })),
            ("join-data", () => new JoinDataCommand().Execute(context, new JoinDataCommand.Settings { Capture = capture, Data = target })),
            ("join-static", () => new JoinStaticCommand().Execute(context, new JoinStaticCommand.Settings
                { Capture = capture, Output = target, BedrockVersion = s.BedrockVersion, Protocol = s.Protocol })),
            ("recipes", () => new RecipesCommand().Execute(context, new RecipesCommand.Settings
            {
                BdsRoot = Path.Combine(s.Reference, "bds"),
                ItemRegistry = Path.Combine(s.Reference, "out", "item_registry.json"),
                Output = Path.Combine(target, "recipes.json.gz"),
                Verify = Path.Combine(s.Reference, "out"),
            })),
            ("furnace-recipes", () => new FurnaceRecipesCommand().Execute(context, new FurnaceRecipesCommand.Settings
            {
                BdsRoot = Path.Combine(s.Reference, "bds"),
                ItemRegistry = Path.Combine(s.Reference, "out", "item_registry.json"),
                Data = target,
            })),
            ("vanilla-dump", () => new VanillaDumpCommand().Execute(context, new VanillaDumpCommand.Settings
                { Dump = Path.Combine(s.Reference, "out", "vanilla_dump.txt"), Data = target })),
            ("block-properties", () => new BlockPropertiesCommand().Execute(context, new BlockPropertiesCommand.Settings
                { Blocks = s.MinecraftDataBlocks, Data = target, Source = s.MinecraftDataSource, Fire = s.Fire })),
            ("pack-tables", () => new PackTablesCommand().Execute(context, new PackTablesCommand.Settings
                { BdsRoot = Path.Combine(s.Reference, "bds"), Data = target })),
            ("manifest", () => new ManifestCommand().Execute(context, new ManifestCommand.Settings { Data = target })),
        ];

        foreach (var (name, run) in steps)
        {
            AnsiConsole.MarkupLineInterpolated(CultureInfo.InvariantCulture, $"[bold]{name}[/]");
            if (run() != 0)
            {
                AnsiConsole.MarkupLineInterpolated(CultureInfo.InvariantCulture, $"[red]{name} failed[/]");
                return 1;
            }
        }

        if (!s.Check) return 0;
        var differences = Compare(s.Data, target);
        Directory.Delete(target, recursive: true);
        foreach (var d in differences) AnsiConsole.MarkupLineInterpolated(CultureInfo.InvariantCulture, $"[red]{d}[/]");
        if (differences.Count == 0) AnsiConsole.MarkupLine("[green]the committed data is what its sources produce[/]");
        else AnsiConsole.MarkupLineInterpolated(CultureInfo.InvariantCulture, $"[red]{differences.Count} files differ[/]");
        return differences.Count == 0 ? 0 : 1;
    }

    private static string CopyToScratch(string data)
    {
        var scratch = Path.Combine(Path.GetTempPath(), "bedrock-data-refresh-" + Guid.NewGuid().ToString("N"));
        foreach (var file in Directory.GetFiles(data, "*", SearchOption.AllDirectories))
        {
            var to = Path.Combine(scratch, Path.GetRelativePath(data, file));
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(file, to);
        }
        return scratch;
    }

    private static List<string> Compare(string committed, string regenerated)
    {
        static Dictionary<string, string> List(string root) => Directory.GetFiles(root, "*", SearchOption.AllDirectories)
            .ToDictionary(f => Path.GetRelativePath(root, f).Replace(Path.DirectorySeparatorChar, '/'), f => f, StringComparer.Ordinal);
        var a = List(committed);
        var b = List(regenerated);
        var differences = new List<string>();
        foreach (var name in a.Keys.Union(b.Keys).Order(StringComparer.Ordinal))
        {
            if (!a.TryGetValue(name, out var left)) differences.Add($"{name}: new file");
            else if (!b.TryGetValue(name, out var right)) differences.Add($"{name}: no longer produced");
            else if (!File.ReadAllBytes(left).AsSpan().SequenceEqual(File.ReadAllBytes(right))) differences.Add($"{name}: content differs");
        }
        return differences;
    }
}
