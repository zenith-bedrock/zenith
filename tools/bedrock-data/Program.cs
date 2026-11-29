using Spectre.Console.Cli;
using Zenith.BedrockData.Commands;

var app = new CommandApp();
app.Configure(config =>
{
    config.SetApplicationName("bedrock-data");

    config.AddCommand<RecipesCommand>("recipes")
        .WithDescription("Build recipes.json.gz from a stock BDS install's behaviour packs, oracle-verified against a CraftingData capture.");

    config.AddCommand<JoinStaticCommand>("join-static")
        .WithDescription("Import the captured join packets the server decodes into a model at load (world clocks, game rules, unlocked recipes).");

    config.AddCommand<CatalogsCommand>("catalogs")
        .WithDescription("Build item_palette.json and creative_items.json from captured ItemRegistry and CreativeContent packets (ADR 185).");

    config.AddCommand<UpdateBlockStatesCommand>("update-block-states")
        .WithDescription("Replace named block families in block_palette.nbt with a reference state list, computing their network hashes (ADR 185).");

    config.AddCommand<JoinDataCommand>("join-data")
        .WithDescription("Build data/join/* and the jigsaw NBT from a BDS join capture, decoded with the server's typed packets (ADR 185).");

    config.AddCommand<VanillaDumpCommand>("vanilla-dump")
        .WithDescription("Build vanilla_items.json and vanilla_blocks.json from the lines the bds-dump behaviour pack printed on a stock BDS (ADR 186).");

    config.AddCommand<BlockPropertiesCommand>("block-properties")
        .WithDescription("Rebuild block_properties.json: hardness, blast resistance and light from a minecraft-data Bedrock blocks.json (ADR 186).");

    config.AddCommand<FurnaceRecipesCommand>("furnace-recipes")
        .WithDescription("Build furnace_recipes.json from the minecraft:recipe_furnace files of the BDS behaviour packs (ADR 188).");

    config.AddCommand<PackTablesCommand>("pack-tables")
        .WithDescription("Rewrite the pack-owned fields of mobs.json, loot_tables.json, spawns.json and biome_tags.json from the BDS behaviour packs (ADR 187).");

    config.AddCommand<RefreshCommand>("refresh")
        .WithDescription("Regenerate every derived data file from its sources; --check proves the committed data is reproducible (ADR 185, 186).");

    config.AddCommand<ManifestCommand>("manifest")
        .WithDescription("Recompute the hashes in src/zenith/data/manifest.json; fail on a data file without provenance (ADR 185).");

    config.AddCommand<ImportCommand>("import")
        .WithDescription("Import a verified BDS/Endstone bundle into the embedded block/item/creative/biome assets.");
});

return app.Run(args);
