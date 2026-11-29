using System.Text.Json;
using Xunit;
using Zenith.Gameplay.Inventory;
using Zenith.Nbt;
using Zenith.Player;
using Zenith.World;

namespace Zenith.Tests;

/// <summary>
/// ADR §189: enchantments are typed. Names, max levels and what each item takes come from BDS; wire ids from the table, checked against the
/// BDS creative capture. A stack's enchantments live in its user-data NBT, so they travel and persist with it; loot reads silk touch.
/// </summary>
public sealed class EnchantmentTests
{
    private static EnchantmentRegistry Registry => EnchantmentRegistry.Current;

    private static StackId Item(string name) => StackId.FromItem(ItemPalette.Current.Require(name));

    [Fact]
    public void Every_BDS_enchantment_has_a_wire_id_and_the_creative_books_agree()
    {
        Assert.Equal(VanillaItems.Current.Enchantments.Count, Registry.All.Count());
        Assert.Equal(16, Registry.Require(EnchantmentNames.SilkTouch).Id);
        Assert.Equal(1, Registry.Require(EnchantmentNames.SilkTouch).MaxLevel);
        Assert.Equal(5, Registry.Require("efficiency").MaxLevel);

        // Every enchanted book BDS puts in the creative inventory names an id the table knows, up to that enchantment's max level.
        using var stream = typeof(EnchantmentRegistry).Assembly.GetManifestResourceStream("creative_items.json")!;
        using var doc = JsonDocument.Parse(stream);
        var highest = new Dictionary<short, int>();
        foreach (var entry in doc.RootElement.GetProperty("items").EnumerateArray())
        {
            if (entry.GetProperty("id").GetString() != "minecraft:enchanted_book" || !entry.TryGetProperty("nbt_b64", out var nbt)) continue;
            var root = NbtCodec.Decode(Convert.FromBase64String(nbt.GetString()!), NbtEncoding.LittleEndian).Root.Tag.AsCompound();
            Assert.True(root.TryGetList("ench", out var list));
            foreach (var tag in list.Items)
            {
                var e = tag.AsCompound();
                short id = 0, level = 0;
                foreach (var (key, value) in e.Entries)
                {
                    if (key == "id") Assert.True(value.TryGetShort(out id));
                    if (key == "lvl") Assert.True(value.TryGetShort(out level));
                }
                highest[id] = Math.Max(highest.GetValueOrDefault(id), level);
            }
        }
        Assert.Equal(Registry.All.Count(), highest.Count);
        foreach (var (id, level) in highest)
        {
            Assert.True(Registry.TryGet(id, out var type), $"creative book id {id}");
            Assert.Equal(type.MaxLevel, level);
        }
    }

    [Fact]
    public void Which_items_take_an_enchantment_comes_from_BDS()
    {
        Assert.True(VanillaItems.Current.Accepts("minecraft:diamond_pickaxe", EnchantmentNames.SilkTouch));
        Assert.True(VanillaItems.Current.Accepts("minecraft:bow", EnchantmentNames.Flame));
        Assert.False(VanillaItems.Current.Accepts("minecraft:stick", EnchantmentNames.SilkTouch));
        Assert.False(VanillaItems.Current.Accepts("minecraft:diamond_pickaxe", EnchantmentNames.Flame));
    }

    [Fact]
    public void Enchantments_are_read_and_written_over_the_stacks_NBT_keeping_its_other_state()
    {
        var silk = Registry.Require(EnchantmentNames.SilkTouch);
        var efficiency = Registry.Require(EnchantmentNames.Efficiency);
        var pickaxe = Item("minecraft:diamond_pickaxe").WithDamage(12);
        Assert.Equal(0, ItemEnchantments.LevelOf(pickaxe, silk));
        Assert.Empty(ItemEnchantments.Of(pickaxe, Registry));

        var enchanted = ItemEnchantments.With(ItemEnchantments.With(pickaxe, silk, 1), efficiency, 4);
        Assert.Equal(1, ItemEnchantments.LevelOf(enchanted, silk));
        Assert.Equal(4, ItemEnchantments.LevelOf(enchanted, efficiency));
        Assert.Equal(12, enchanted.Damage);
        Assert.NotEqual(pickaxe, enchanted);                       // an enchanted tool is not the same stack as a plain one
        Assert.Equal(2, ItemEnchantments.Of(enchanted, Registry).Count);

        var stronger = ItemEnchantments.With(enchanted, efficiency, 5);
        Assert.Equal(5, ItemEnchantments.LevelOf(stronger, efficiency));
        Assert.Equal(2, ItemEnchantments.Of(stronger, Registry).Count);

        var plain = ItemEnchantments.With(ItemEnchantments.With(stronger, silk, 0), efficiency, 0);
        Assert.Equal(pickaxe, plain);                              // nothing left: no tag at all, as a fresh stack
        Assert.Throws<ArgumentException>(() => ItemEnchantments.With(StackId.FromBlock(Blocks.Stone), silk, 1));
    }

    [Fact]
    public void An_enchanted_stack_survives_a_save()
    {
        var silk = Registry.Require(EnchantmentNames.SilkTouch);
        var axe = ItemEnchantments.With(Item("minecraft:iron_axe"), silk, 1);
        var blob = SlotBlob.Pack([new InventorySlot(axe, 1)]);
        var back = new InventorySlot[1];
        Assert.True(SlotBlob.TryUnpack(blob, back));
        Assert.Equal(axe, back[0].Id);
        Assert.Equal(1, ItemEnchantments.LevelOf(back[0].Id, silk));
    }

    [Fact]
    public void Silk_touch_gets_what_the_definition_names_and_only_where_it_names_it()
    {
        Assert.True(Blocks.TryGetDefaultRuntimeId("minecraft:campfire", out var campfire));
        var silkAxe = ItemEnchantments.With(Item("minecraft:diamond_axe"), Registry.Require(EnchantmentNames.SilkTouch), 1);
        var tool = LootTool.Of(silkAxe);
        Assert.Equal(1, tool.SilkTouch);
        Assert.Equal(LootTool.None, LootTool.Of(Item("minecraft:diamond_axe")));
        Assert.True(BlockLoot.HasSilkDrop(campfire));
        Assert.False(BlockLoot.HasSilkDrop(Blocks.Stone));

        var drops = new List<BlockDrop>();
        BlockLoot.Roll(campfire, new Random(1), drops, tool);
        Assert.Equal(Item("minecraft:campfire"), Assert.Single(drops).Id);

        drops.Clear();
        BlockLoot.Roll(campfire, new Random(1), drops);
        Assert.Equal(Item("minecraft:charcoal"), Assert.Single(drops).Id);

        drops.Clear();
        BlockLoot.Roll(Blocks.Stone, new Random(1), drops, tool);   // no silk drop named: the regular drop
        Assert.Equal(BlockLoot.DropFor(Blocks.Stone), Assert.Single(drops).Id);
    }
}
