using System.Diagnostics;
using Zenith.Gameplay.Entities;
using Zenith.Gameplay.Inventory;
using Zenith.Logging;
using Zenith.World;

namespace Zenith.Server.Composition;

/// <summary>
/// Required catalogs prepared before storage, gameplay or transports start. This is internal boot composition,
/// not an extension registry. Keep dependencies explicit and validation with the resource that owns it.
/// </summary>
sealed record ServerResources(
    BlockPalette Blocks,
    ItemPalette Items,
    RecipeRegistry Recipes,
    BrewingRecipeRegistry Brewing,
    ItemDurability Durability,
    CreativeCatalog Creative,
    Zenith.Packets.JoinData JoinData,
    FurnaceRecipes FurnaceRecipes,
    FurnaceFuels FurnaceFuels,
    Zenith.Protocol.JoinPackets JoinPackets)
{
    public static ServerResources Load(ILogger logger)
    {
        // Before any catalog is parsed: every data file is the one the manifest records, built for the protocol the server speaks (ADR §185).
        LoadStage("data manifest", () =>
        {
            var assembly = typeof(ServerResources).Assembly;
            var problems = DataManifest.Load(assembly).Verify(assembly, ServerIdentity.ProtocolVersion);
            if (problems.Count > 0) throw new InvalidOperationException(string.Join("; ", problems));
            return true;
        });
        var blocks = LoadStage("block palette", () =>
        {
            // The block tables are process-wide and immutable once loaded (ADR §185, §186). A second load in the same process (a test,
            // an in-process restart) reuses them: replacing them would hand every holder of a block family (the random-tick behaviours,
            // the light filters) a family the catalog no longer knows, in the middle of whatever is running.
            global::Zenith.World.Blocks.EnsureLoadedEmbedded();
            return global::Zenith.World.Blocks.Palette;
        });
        var items = LoadStage("item palette and block tables", () =>
        {
            var palette = ItemPaletteLoader.FromEmbeddedResource();
            string[] required = ["air", "stone", "grass_block", "dirt", "oak_planks", "oak_log", "oak_leaves",
                "sand", "gravel", "bedrock", "water", "cobblestone", "deepslate", "chest"];
            foreach (var name in required) palette.Require($"minecraft:{name}");
            // Saved item stacks are resolved by name against this palette (ADR §185).
            ItemPalette.SetCurrent(palette);
            // Tool kinds and tiers, recipe tags, stack sizes and durability as a stock BDS reports them (ADR §186).
            var vanilla = VanillaItems.LoadEmbedded();
            VanillaItems.SetCurrent(vanilla);
            Tools.Load(palette, vanilla);
            ItemStackLimits.Load(palette, vanilla);
            BlockLoot.Load(palette);
            return palette;
        });
        // The vanilla data tables are process-wide and immutable (ADR §182). Force them here, so a bad data file stops the boot with the
        // stage named, instead of failing at its first use in play (the effect table used to load at the first effect).
        LoadStage("gameplay data tables", () =>
        {
            _ = Zenith.Gameplay.Survival.EffectTable.Default;
            _ = Zenith.Gameplay.Survival.PotionTable.Default;
            _ = global::Zenith.World.BiomeCatalog.Default;
            _ = Zenith.Gameplay.Filters.FilterRegistry.Default;
            _ = EntityRules.Default;
            _ = SpawnTable.Default;
            _ = MobDefinitions.All;
            return true;
        });
        var recipes = LoadStage("recipes", () => RecipeRegistry.CreateDefault(items));
        var brewing = LoadStage("brewing recipes", () => BrewingRecipeRegistry.CreateDefault(items));
        var durability = LoadStage("item durability", () => ItemDurability.Load(items, VanillaItems.Current));
        // Enchantments: names and levels from BDS, wire ids from the table (ADR §189); process-wide, like the other item tables.
        LoadStage("enchantments", () =>
        {
            var registry = EnchantmentRegistry.Load(VanillaItems.Current);
            EnchantmentRegistry.SetCurrent(registry);
            return registry;
        });
        // Smelting from the BDS packs and fuel times (ADR §188); the fuel table is process-wide, like the other item tables.
        var furnaceRecipes = LoadStage("furnace recipes", () =>
        {
            var recipes = FurnaceRecipes.LoadEmbedded(items);
            FurnaceRecipes.SetCurrent(recipes);
            return recipes;
        });
        var furnaceFuels = LoadStage("furnace fuels", () =>
        {
            var fuels = FurnaceFuels.LoadEmbedded(items);
            FurnaceFuels.SetCurrent(fuels);
            return fuels;
        });
        // The vanilla join packets that are the same for every player, typed and checked against BDS (ADR §185).
        var joinData = LoadStage("join data", () => Zenith.Packets.JoinData.LoadEmbedded());
        var creative = LoadStage("creative catalog", () =>
        {
            var catalog = CreativeCatalog.CreateDefault(items);
            catalog.Freeze();
            return catalog;
        });
        // Species constructors also use these definitions. Validate every row, including species not spawned yet.
        LoadStage("mob definitions", () =>
        {
            MobDefinitions.ValidateLoot(items);
            return true;
        });
        // What every joining client is sent unchanged, encoded once (ADR §190).
        var joinPackets = LoadStage("join packets", () => Zenith.Protocol.JoinPackets.Build(joinData, items, creative, recipes, brewing));
        return new ServerResources(blocks, items, recipes, brewing, durability, creative, joinData, furnaceRecipes, furnaceFuels, joinPackets);

        T LoadStage<T>(string name, Func<T> load)
        {
            var started = Stopwatch.GetTimestamp();
            try
            {
                var resource = load();
                logger.Info($"startup: {name} ready in {Stopwatch.GetElapsedTime(started).TotalMilliseconds:F1} ms");
                return resource;
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException($"Startup resource '{name}' failed: {ex.Message}", ex);
            }
        }
    }
}
