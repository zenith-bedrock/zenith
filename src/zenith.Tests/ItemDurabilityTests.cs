using Xunit;
using Zenith.Gameplay.Inventory;
using Zenith.World;

namespace Zenith.Tests;

/// <summary>Durability is what BDS reports per item (vanilla_items.json, ADR §186).</summary>
public class ItemDurabilityTests
{
    private static readonly ItemPalette Palette = ItemPaletteLoader.FromEmbeddedResource();
    private static readonly ItemDurability Table = ItemDurability.Create(Palette, VanillaItems.LoadEmbedded());

    [Fact]
    public void The_table_knows_every_tier_of_tool_and_armor()
    {
        Assert.True(Table.Count > 80);
        AssertMax("minecraft:wooden_pickaxe", 59);
        AssertMax("minecraft:golden_pickaxe", 32);
        AssertMax("minecraft:iron_pickaxe", 250);
        AssertMax("minecraft:diamond_sword", 1561);
        AssertMax("minecraft:netherite_shovel", 2031);
        AssertMax("minecraft:copper_helmet", 121);
        AssertMax("minecraft:elytra", 432);
        AssertMax("minecraft:shears", 238);
        Assert.False(Table.TryGetMax(StackId.FromItem(Palette.Require("minecraft:stick")), out _));
    }

    [Fact]
    public void Blocks_never_wear_even_when_their_runtime_id_collides_with_an_item_id()
    {
        Assert.False(Table.TryGetMax(StackId.FromBlock(Palette.Require("minecraft:iron_pickaxe")), out _));
    }

    private static void AssertMax(string name, int expected)
    {
        Assert.True(Table.TryGetMax(StackId.FromItem(Palette.Require(name)), out var max), name);
        Assert.Equal(expected, max);
    }
}
