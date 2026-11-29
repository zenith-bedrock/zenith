using System.Text.RegularExpressions;
using Xunit;
using Zenith.Gameplay.Survival;
using Zenith.World;

namespace Zenith.Tests;

/// <summary>ADR §186: tool kinds and tiers, stack sizes and durability come from what BDS reported (<c>data/vanilla_items.json</c>).</summary>
public sealed partial class VanillaItemFactsTests
{
    private static readonly VanillaItems Items = VanillaItems.LoadEmbedded();

    [Theory]
    [InlineData("minecraft:wooden_pickaxe", "Pickaxe", "Wood")]
    [InlineData("minecraft:golden_pickaxe", "Pickaxe", "Gold")]
    [InlineData("minecraft:copper_axe", "Axe", "Copper")]
    [InlineData("minecraft:netherite_shovel", "Shovel", "Netherite")]
    [InlineData("minecraft:golden_hoe", "Hoe", "Gold")]
    [InlineData("minecraft:diamond_sword", "Sword", "Diamond")]
    [InlineData("minecraft:shears", "Shears", "None")]
    [InlineData("minecraft:stick", "None", "None")]
    public void Tool_kind_and_tier_come_from_the_items_BDS_tags(string name, string kindName, string tierName)
    {
        var kind = Enum.Parse<ToolKind>(kindName);
        var tier = Enum.Parse<ToolTier>(tierName);
        Assert.Equal(new ToolInfo(kind, tier), Items.ToolOf(name));
        if (kind != ToolKind.None) Assert.Equal(new ToolInfo(kind, tier), Tools.AsTool(ItemPalette.Current.Require(name)));
    }

    [Fact]
    public void Every_tiered_digging_tool_BDS_reports_has_a_tier()
    {
        var tools = Items.Names.Select(n => (Name: n, Tool: Items.ToolOf(n)))
            .Where(t => t.Tool.Kind is ToolKind.Pickaxe or ToolKind.Axe or ToolKind.Shovel or ToolKind.Hoe)
            .ToArray();
        Assert.Equal(7 * 4, tools.Length);
        Assert.All(tools, t => Assert.NotEqual(ToolTier.None, t.Tool.Tier));
    }

    [Fact]
    public void Every_item_BDS_tags_as_food_has_a_food_row()
    {
        var food = FoodItems.Names.ToHashSet(StringComparer.Ordinal);
        var tagged = Items.Names.Where(n => Items.HasTag(n, "minecraft:is_food")).ToArray();
        Assert.NotEmpty(tagged);
        Assert.All(tagged, name => Assert.Contains(name, food));
    }

    [Fact]
    public void Every_item_BDS_tags_as_armor_has_an_armor_row()
    {
        var armor = ArmorItems.Names.ToHashSet(StringComparer.Ordinal);
        var tagged = Items.Names.Where(n => Items.HasTag(n, "minecraft:is_armor")).ToArray();
        Assert.Equal(30, tagged.Length);
        Assert.All(tagged, name => Assert.Contains(name, armor));
    }

    [Fact]
    public void Stack_sizes_are_what_BDS_reports()
    {
        Assert.Equal(16, Items.MaxStackOf("minecraft:ender_pearl"));
        Assert.Equal(1, Items.MaxStackOf("minecraft:netherite_sword"));
        Assert.Equal(64, Items.MaxStackOf("minecraft:stone"));
        Assert.Equal(16, ItemStackLimits.For(StackId.FromItem(ItemPalette.Current.Require("minecraft:snowball"))));
    }

    /// <summary>The server loads every vanilla table in <c>ServerResources.Load</c>; no lookup loads the embedded data on its own.</summary>
    [Fact]
    public void Only_the_boot_and_the_explicit_test_loaders_read_embedded_tables()
    {
        string[] allowed =
        [
            "Server/Composition/ServerResources.cs", "World/Blocks.cs", "World/ItemPalette.cs", "World/VanillaItems.cs",
        ];
        var root = RepoPaths.Source();
        var offenders = Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
            .Select(f => (Path: Path.GetRelativePath(root, f).Replace('\\', '/'), Text: File.ReadAllText(f)))
            .Where(f => !f.Path.StartsWith("obj/", StringComparison.Ordinal) && !f.Path.StartsWith("bin/", StringComparison.Ordinal))
            .Where(f => !allowed.Contains(f.Path) && EmbeddedLoadCall().IsMatch(f.Text))
            .Select(f => f.Path)
            .ToArray();
        Assert.Empty(offenders);
    }

    // A call with no arguments (not a definition): "X.FromEmbeddedResource()" or "X.LoadEmbedded()".
    [GeneratedRegex(@"\w\.(FromEmbeddedResource|LoadEmbedded)\(\)")]
    private static partial Regex EmbeddedLoadCall();
}
