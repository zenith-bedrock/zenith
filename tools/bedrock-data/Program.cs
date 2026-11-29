using Spectre.Console.Cli;
using Zenith.BedrockData.Commands;

var app = new CommandApp();
app.Configure(config =>
{
    config.SetApplicationName("bedrock-data");

    config.AddCommand<RecipesCommand>("recipes")
        .WithDescription("Build recipes.json.gz from a stock BDS install's behaviour packs, oracle-verified against a CraftingData capture.");

    config.AddCommand<DurabilityCommand>("durability")
        .WithDescription("Build item_durability.json from a minecraft-data Bedrock items.json, cross-checked against the embedded item palette.");

    config.AddCommand<StackSizesCommand>("stack-sizes")
        .WithDescription("Build item_stack_sizes.json by item name from minecraft-data Bedrock items.json.");

    config.AddCommand<JoinStaticCommand>("join-static")
        .WithDescription("Import the captured join packets the server decodes into a model at load (world clocks, game rules, unlocked recipes).");

    config.AddCommand<CatalogsCommand>("catalogs")
        .WithDescription("Build item_palette.json and creative_items.json from captured ItemRegistry and CreativeContent packets (ADR 185).");

    config.AddCommand<UpdateBlockStatesCommand>("update-block-states")
        .WithDescription("Replace named block families in block_palette.nbt with a reference state list, computing their network hashes (ADR 185).");

    config.AddCommand<JoinDataCommand>("join-data")
        .WithDescription("Build data/join/* and the jigsaw NBT from a BDS join capture, decoded with the server's typed packets (ADR 185).");

    config.AddCommand<ManifestCommand>("manifest")
        .WithDescription("Recompute the hashes in src/zenith/data/manifest.json; fail on a data file without provenance (ADR 185).");

    config.AddCommand<ImportCommand>("import")
        .WithDescription("Import a verified BDS/Endstone bundle into the embedded block/item/creative/biome assets.");
});

return app.Run(args);
