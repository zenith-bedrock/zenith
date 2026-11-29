using System.Collections.Frozen;
using System.Text.Json;
using Xunit;
using Zenith.World;

namespace Zenith.Tests;

/// <summary>
/// ADR §186: how blocks dig, which tools get their loot and which ones fall are what a stock BDS 1.26.63.1 reported
/// (<c>data/vanilla_blocks.json</c>), not hand tables.
/// </summary>
public sealed class VanillaBlockFactsTests
{
    private static readonly FrozenDictionary<string, BlockFact> Facts = VanillaBlocks.LoadEmbedded();
    private static readonly VanillaItems Items = VanillaItems.LoadEmbedded();

    private static string[] SampledTools()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(RepoPaths.Source("data", VanillaBlocks.ResourceName)));
        return doc.RootElement.GetProperty("sampled_tools").EnumerateArray().Select(e => e.GetString()!).ToArray();
    }

    private static ToolInfo ToolFor(string sample) => sample == BlockFact.Hand ? ToolInfo.None : Items.ToolOf(sample);

    /// <summary>
    /// For every block and every tool the dump sampled, the server grants loot whenever BDS gave some, and withholds it whenever BDS gave none
    /// and the block's loot needs a tool. The rule is read from the netherite tools and the tier tags, so the wooden-to-diamond pickaxes check
    /// the tier levels against what BDS actually dropped. The one tolerated difference: a block whose loot a bare hand gets (leaves, grass)
    /// may have rolled nothing for one tool in its 32 rolls; that is a rare drop missed, not a rule.
    /// </summary>
    [Fact]
    public void The_harvest_rule_matches_what_BDS_dropped_for_every_block_and_sampled_tool()
    {
        var mismatches = new List<string>();
        var tools = SampledTools();
        Assert.Contains("minecraft:golden_pickaxe", tools);
        foreach (var (name, fact) in Facts)
        {
            if (fact.LootWith is not { } loot) continue;
            var (harvest, kinds) = fact.HarvestRule();
            var profile = new DigProfile(1, fact.EffectiveTools, harvest, kinds, fact.MinHarvestLevel);
            foreach (var tool in tools)
            {
                var granted = BreakDuration.IsHarvestable(profile, ToolFor(tool));
                var dropped = loot.Contains(tool);
                if (dropped && !granted) mismatches.Add($"{name}: BDS dropped loot for {tool}, the server withholds it");
                if (granted && !dropped && harvest != Harvest.Any) mismatches.Add($"{name}: BDS dropped nothing for {tool}, the server grants loot");
            }
        }
        Assert.Empty(mismatches);
    }

    [Fact]
    public void Only_the_experimental_blocks_BDS_could_not_roll_loot_for_lack_a_loot_rule()
    {
        var withoutLoot = Facts.Where(f => f.Value.LootWith is null).Select(f => f.Key).Order().ToArray();
        Assert.Equal(["minecraft:disc_press", "minecraft:ice_crystal", "minecraft:icicle"], withoutLoot);
    }

    [Fact]
    public void Every_block_type_BDS_registers_is_in_the_palette_and_has_a_hardness()
    {
        var palette = BlockPaletteLoader.FromEmbeddedResource();
        var properties = BlockPropertiesLoader.FromEmbeddedResource();
        Assert.Equal(1480, Facts.Count);
        Assert.All(Facts.Keys, name => Assert.True(palette.TryGet(name, out _), name));
        Assert.All(Facts.Keys, name => Assert.True(properties.ContainsKey(name), name));
    }

    [Fact]
    public void The_blocks_that_fall_are_the_ones_BDS_turned_into_falling_blocks()
    {
        Assert.Equal(28, Facts.Count(f => f.Value.Falls));
        foreach (var name in new[] { "sand", "red_sand", "gravel", "white_concrete_powder", "anvil", "dragon_egg", "scaffolding", "snow_layer", "suspicious_sand" })
            Assert.True(Blocks.IsGravity(Blocks.Palette.Require("minecraft:" + name)), name);
        foreach (var name in new[] { "stone", "dirt", "white_concrete", "oak_planks" })
            Assert.False(Blocks.IsGravity(Blocks.Palette.Require("minecraft:" + name)), name);
    }

    /// <summary>
    /// The script API rolls loot for a block's default state without its block entity, so drops a block entity or another state decides
    /// (banners, the decorated pot) read as "never". A supported block that BDS says never drops must not declare a drop of its own; when one
    /// does, the two sources disagree and this fails instead of the definition being silently overridden.
    /// </summary>
    [Fact]
    public void A_supported_block_BDS_never_drops_declares_no_drop_of_its_own()
    {
        var conflicts = Blocks.Catalog.States.Families
            .Where(f => f.Kind != BlockKind.Unsupported && f.Dig is { Harvest: Harvest.Never })
            .Where(f => f.Definition?.Drop is { Count: > 0 })
            .Select(f => f.Name)
            .ToArray();
        Assert.Empty(conflicts);
    }

    [Theory]
    [InlineData("iron_bars")]
    [InlineData("copper_chain")]
    [InlineData("redstone_block")]
    public void Blocks_the_old_tables_gave_too_high_a_tier_drop_with_a_wooden_pickaxe(string name)
    {
        Assert.True(Blocks.TryGetDigProfile(Blocks.Palette.Require("minecraft:" + name), out var profile), name);
        Assert.True(BreakDuration.IsHarvestable(profile, Items.ToolOf("minecraft:wooden_pickaxe")), name);
    }

    [Fact]
    public void Blocks_new_in_1_26_can_be_mined_in_survival()
    {
        foreach (var name in new[] { "cinnabar", "polished_sulfur", "poplar_planks", "white_wool_slab", "red_concrete_stairs" })
            Assert.True(BreakDuration.BreakTicks(Blocks.Palette.Require("minecraft:" + name)) > 0, name);
    }
}
