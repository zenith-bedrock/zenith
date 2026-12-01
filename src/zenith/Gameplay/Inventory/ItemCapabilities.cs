using Zenith.Gameplay.Survival;
using Zenith.World;

namespace Zenith.Gameplay.Inventory;

enum ThrowableKind : byte
{
    Snowball = 1,
    SplashPotion = 3,
    LingeringPotion = 4
}

/// <summary>Declarative plan returned by <see cref="IConsumableItem"/>; committed by <see cref="HungerSystem"/>.</summary>
readonly record struct ConsumableUsePlan(
    int Nutrition,
    float Saturation,
    int UseTicks,
    bool AlwaysEdible,
    string? Remainder,
    bool ClearsEffects,
    IReadOnlyList<EffectSpec> Effects);

/// <summary>Declarative plan returned by <see cref="IThrowableItem"/>; committed by <see cref="ItemUseSystem"/>.</summary>
readonly record struct ThrowableUsePlan(ThrowableKind Kind, PotionDefinition? Potion);

/// <summary>Declarative plan returned by <see cref="IUsableItem"/>; committed by <see cref="ItemUseSystem"/>.</summary>
readonly record struct UsableBlockPlan(int TargetX, int TargetY, int TargetZ, StackId Replacement);

/// <summary>Small item-capability interface for eaten/drunk items (plan 005 phase H). Returns a value plan without mutating inventory.</summary>
interface IConsumableItem
{
    bool TryPlanConsume(ItemPalette palette, StackId stackId, out ConsumableUsePlan plan);
}

/// <summary>Small item-capability interface for right-click thrown items (snowballs, splash/lingering potions). An arrow is not thrown by hand (ADR §207).</summary>
interface IThrowableItem
{
    bool TryPlanThrow(ItemPalette palette, StackId stackId, out ThrowableUsePlan plan);
}

/// <summary>Small item-capability interface for block-targeted item uses (such as filling glass bottles from water).</summary>
interface IUsableItem
{
    bool TryPlanUseOnBlock(ItemPalette palette, StackId stackId, World.World world, int x, int y, int z, byte face, out UsableBlockPlan plan);
}

/// <summary>Composes the vanilla consumable, throwable and usable item definitions behind one stateless facade.</summary>
static class ItemCapabilities
{
    private static readonly IConsumableItem[] Consumables = [new FoodAndPotionConsumable()];
    private static readonly IThrowableItem[] Throwables = [new PotionThrowable(), new SnowballThrowable()];
    private static readonly IUsableItem[] Usables = [new GlassBottleWaterUsable()];

    public static bool TryPlanConsume(ItemPalette palette, StackId stackId, out ConsumableUsePlan plan)
    {
        foreach (var c in Consumables)
            if (c.TryPlanConsume(palette, stackId, out plan)) return true;
        plan = default;
        return false;
    }

    public static bool TryPlanThrow(ItemPalette palette, StackId stackId, out ThrowableUsePlan plan)
    {
        foreach (var t in Throwables)
            if (t.TryPlanThrow(palette, stackId, out plan)) return true;
        plan = default;
        return false;
    }

    public static bool TryPlanUseOnBlock(
        ItemPalette palette, StackId stackId, World.World world, int x, int y, int z, byte face, out UsableBlockPlan plan)
    {
        foreach (var u in Usables)
            if (u.TryPlanUseOnBlock(palette, stackId, world, x, y, z, face, out plan)) return true;
        plan = default;
        return false;
    }

    public static bool IsGlassBottle(ItemPalette palette, StackId stackId) =>
        stackId.IsItem && palette.TryGetName(stackId.Value, out var name) && name == ItemNames.GlassBottle;

    /// <summary>The rideable minecart's item, which puts a minecart on a rail (ADR §405).</summary>
    public static bool IsMinecart(ItemPalette palette, StackId stackId) =>
        stackId.IsItem && palette.TryGetName(stackId.Value, out var name) && name == ItemNames.Minecart;

    private sealed class FoodAndPotionConsumable : IConsumableItem
    {
        public bool TryPlanConsume(ItemPalette palette, StackId stackId, out ConsumableUsePlan plan)
        {
            if (FoodItems.TryGet(palette, stackId, out var food))
            {
                plan = new ConsumableUsePlan(
                    food.Nutrition,
                    food.Saturation,
                    food.UseTicks,
                    food.AlwaysEdible,
                    food.Remainder,
                    food.ClearsEffects,
                    food.Effects ?? []);
                return true;
            }

            plan = default;
            return false;
        }
    }

    private sealed class PotionThrowable : IThrowableItem
    {
        public bool TryPlanThrow(ItemPalette palette, StackId stackId, out ThrowableUsePlan plan)
        {
            if (PotionItems.TryResolveBottle(palette, stackId, out var itemName, out var potion))
            {
                if (itemName == ItemNames.SplashPotion)
                {
                    plan = new ThrowableUsePlan(ThrowableKind.SplashPotion, potion);
                    return true;
                }

                if (itemName == ItemNames.LingeringPotion)
                {
                    plan = new ThrowableUsePlan(ThrowableKind.LingeringPotion, potion);
                    return true;
                }
            }

            plan = default;
            return false;
        }
    }

    private sealed class SnowballThrowable : IThrowableItem
    {
        public bool TryPlanThrow(ItemPalette palette, StackId stackId, out ThrowableUsePlan plan)
        {
            plan = default;
            if (!stackId.IsItem || !palette.TryGetName(stackId.Value, out var name))
                return false;

            if (name != ItemNames.Snowball)
                return false;
            plan = new ThrowableUsePlan(ThrowableKind.Snowball, null);
            return true;
        }
    }

    private sealed class GlassBottleWaterUsable : IUsableItem
    {
        public bool TryPlanUseOnBlock(
            ItemPalette palette, StackId stackId, World.World world, int x, int y, int z, byte face, out UsableBlockPlan plan)
        {
            plan = default;
            if (!IsGlassBottle(palette, stackId) || !palette.TryGet(ItemNames.Potion, out var potionItemId))
                return false;

            if (world.TryGetBlock(x, y, z, out var clicked) && Blocks.FluidOf(clicked) == FluidType.Water)
            {
                plan = new UsableBlockPlan(x, y, z, StackId.FromItem(potionItemId, PotionTable.WaterId));
                return true;
            }

            var (ox, oy, oz) = BlockFaces.Offset(x, y, z, face);
            if (world.TryGetBlock(ox, oy, oz, out var adjacent) && Blocks.FluidOf(adjacent) == FluidType.Water)
            {
                plan = new UsableBlockPlan(ox, oy, oz, StackId.FromItem(potionItemId, PotionTable.WaterId));
                return true;
            }

            return false;
        }
    }
}
