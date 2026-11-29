using Zenith.Gameplay.Inventory;
using Zenith.World;

namespace Zenith.Gameplay.Survival;

/// <summary>
/// Concrete food and drinkable-item facts used by the hunger tick (plan 005 phase H). BDS does not report them for native items, so they
/// stay here; every item BDS tags <c>minecraft:is_food</c> must have a row (<c>VanillaItemFactsTests</c>, ADR §186).
/// </summary>
readonly record struct FoodDefinition(int Nutrition, float Saturation, int UseTicks = 32,
    bool AlwaysEdible = false, string? Remainder = null, bool ClearsEffects = false,
    IReadOnlyList<EffectSpec>? Effects = null);

static class FoodItems
{
    // Food/saturation and status-effect facts cross-checked against PocketMine / Dragonfly item definitions.
    private static readonly Dictionary<string, FoodDefinition> Foods = new(StringComparer.Ordinal)
    {
        ["minecraft:apple"] = new(4, 2.4f),
        ["minecraft:bread"] = new(5, 6),
        ["minecraft:carrot"] = new(3, 4.8f),
        ["minecraft:potato"] = new(1, 0.6f),
        ["minecraft:baked_potato"] = new(5, 7.2f),
        ["minecraft:melon_slice"] = new(2, 1.2f),
        ["minecraft:cooked_beef"] = new(8, 12.8f),
        ["minecraft:cooked_porkchop"] = new(8, 12.8f),
        ["minecraft:cooked_chicken"] = new(6, 7.2f),
        ["minecraft:cooked_cod"] = new(5, 6),
        ["minecraft:cooked_salmon"] = new(6, 9.6f),
        ["minecraft:cooked_mutton"] = new(6, 9.6f),
        ["minecraft:cooked_rabbit"] = new(5, 6),
        ["minecraft:beef"] = new(3, 1.8f),
        ["minecraft:porkchop"] = new(3, 0.6f),
        ["minecraft:chicken"] = new(2, 1.2f, Effects: [new EffectSpec(EffectType.Hunger, 0, 600, 0.3f)]),
        ["minecraft:mutton"] = new(2, 1.2f),
        ["minecraft:rabbit"] = new(3, 1.8f),
        ["minecraft:cod"] = new(2, 0.4f),
        ["minecraft:salmon"] = new(2, 0.2f),
        ["minecraft:tropical_fish"] = new(1, 0.2f),
        ["minecraft:pufferfish"] = new(1, 0.2f, Effects:
        [
            new EffectSpec(EffectType.Poison, 1, 1200),
            new EffectSpec(EffectType.Hunger, 2, 300),
            new EffectSpec(EffectType.Nausea, 0, 300),
        ]),
        ["minecraft:beetroot"] = new(1, 1.2f),
        ["minecraft:cookie"] = new(2, 0.4f),
        ["minecraft:pumpkin_pie"] = new(8, 4.8f),
        ["minecraft:dried_kelp"] = new(1, 0.6f, UseTicks: 16),
        ["minecraft:sweet_berries"] = new(2, 1.2f),
        ["minecraft:glow_berries"] = new(2, 0.4f),
        ["minecraft:golden_carrot"] = new(6, 14.4f),
        ["minecraft:golden_apple"] = new(4, 9.6f, AlwaysEdible: true, Effects:
        [
            new EffectSpec(EffectType.Regeneration, 1, 100),
            new EffectSpec(EffectType.Absorption, 0, 2400),
        ]),
        ["minecraft:enchanted_golden_apple"] = new(4, 9.6f, AlwaysEdible: true, Effects:
        [
            new EffectSpec(EffectType.Regeneration, 1, 400),
            new EffectSpec(EffectType.Absorption, 3, 2400),
            new EffectSpec(EffectType.Resistance, 0, 6000),
            new EffectSpec(EffectType.FireResistance, 0, 6000),
        ]),
        ["minecraft:chorus_fruit"] = new(4, 2.4f, AlwaysEdible: true),
        ["minecraft:rotten_flesh"] = new(4, 0.8f, Effects: [new EffectSpec(EffectType.Hunger, 0, 600, 0.8f)]),
        ["minecraft:spider_eye"] = new(2, 3.2f, Effects: [new EffectSpec(EffectType.Poison, 0, 100)]),
        ["minecraft:poisonous_potato"] = new(2, 1.2f, Effects: [new EffectSpec(EffectType.Poison, 0, 100, 0.6f)]),
        ["minecraft:mushroom_stew"] = new(6, 7.2f, Remainder: "minecraft:bowl"),
        ["minecraft:beetroot_soup"] = new(6, 7.2f, Remainder: "minecraft:bowl"),
        ["minecraft:rabbit_stew"] = new(10, 12, Remainder: "minecraft:bowl"),
        ["minecraft:suspicious_stew"] = new(6, 7.2f, Remainder: "minecraft:bowl"),
        [ItemNames.MilkBucket] = new(0, 0f, AlwaysEdible: true, Remainder: ItemNames.Bucket, ClearsEffects: true),
        [ItemNames.Potion] = new(0, 0f, AlwaysEdible: true, Remainder: ItemNames.GlassBottle),
        ["minecraft:honey_bottle"] = new(6, 1.2f, UseTicks: 40, AlwaysEdible: true, Remainder: ItemNames.GlassBottle),
    };

    /// <summary>Every item name the table knows, for checking against the item palette.</summary>
    public static IEnumerable<string> Names => Foods.Keys;

    public static bool TryGetNutrition(ItemPalette palette, StackId id, out int nutrition)
    {
        var found = TryGet(palette, id, out var food);
        nutrition = food.Nutrition;
        return found;
    }

    public static bool TryGet(ItemPalette palette, StackId id, out FoodDefinition food)
    {
        food = default;
        if (!id.IsItem || !palette.TryGetName(id.Value, out var name) || !Foods.TryGetValue(name, out food))
            return false;

        if (name == ItemNames.Potion)
        {
            if (!PotionItems.TryResolveBottle(palette, id, out _, out var potion))
                return false;
            food = food with { Effects = potion.Effects };
        }

        return true;
    }
}
