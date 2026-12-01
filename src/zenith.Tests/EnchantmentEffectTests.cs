using Xunit;
using Zenith.Ecs;
using Zenith.Gameplay.Entities;
using Zenith.Gameplay.Inventory;
using Zenith.Gameplay.Survival;
using Zenith.Player;
using Zenith.World;

namespace Zenith.Tests;

/// <summary>ADR §406: the enchantments that change a hit, a weapon, a bow, a crossbow, wear and digging, as Falcon reads BDS.</summary>
public sealed class EnchantmentEffectTests
{
    private static StackId Enchanted(IntentTestFixture fx, string item, params (string Name, int Level)[] enchantments)
    {
        var stack = StackId.FromItem(fx.Context.ItemPalette.Require(item));
        foreach (var (name, level) in enchantments)
            stack = ItemEnchantments.With(stack, EnchantmentRegistry.Current.Require(name), level);
        return stack;
    }

    private static (float Min, float Max) Range(Func<float> sample)
    {
        var values = Enumerable.Range(0, 400).Select(_ => sample()).ToArray();
        return (values.Min(), values.Max());
    }

    [Fact]
    public void Protection_takes_a_random_half_to_all_of_its_factor_at_four_percent_a_point()
    {
        var fx = new IntentTestFixture();
        var player = fx.AddInGamePlayer("armoured");
        // Protection IV on one piece: floor((6 + 16) × 0.75 / 3) = 5, scaled to 3..5 points, 12..20 %.
        Assert.True(player.Inventory.TrySetArmor(0, Enchanted(fx, "minecraft:leather_helmet", (EnchantmentNames.Protection, 4)), 1));
        var random = new Random(4);

        var (min, max) = Range(() => EnchantmentEffects.AfterProtection(player, DamageSource.MeleeFrom(424242), 10f, random));

        Assert.Equal(8f, min, 3);
        Assert.Equal(8.8f, max, 3);
    }

    [Fact]
    public void Feather_falling_guards_only_falls_and_nothing_guards_the_void()
    {
        var fx = new IntentTestFixture();
        var player = fx.AddInGamePlayer("faller");
        // Feather Falling IV: floor((6 + 16) × 2.5 / 3) = 18, scaled to 9..18 points.
        Assert.True(player.Inventory.TrySetArmor(3, Enchanted(fx, "minecraft:leather_boots", (EnchantmentNames.FeatherFalling, 4)), 1));
        var random = new Random(4);

        var (min, max) = Range(() => EnchantmentEffects.AfterProtection(player, DamageSource.Fall, 10f, random));
        Assert.Equal(10f * (1f - 18 * 0.04f), min, 3);
        Assert.Equal(10f * (1f - 9 * 0.04f), max, 3);
        Assert.Equal(10f, EnchantmentEffects.AfterProtection(player, DamageSource.MeleeFrom(424242), 10f, random));
        Assert.Equal(10f, EnchantmentEffects.AfterProtection(player, DamageSource.Void, 10f, random));
    }

    [Fact]
    public void Protection_is_a_damage_stage_after_armour()
    {
        var fx = new IntentTestFixture();
        var player = fx.AddInGamePlayer("armoured");
        Assert.True(player.Inventory.TrySetArmor(0, Enchanted(fx, "minecraft:leather_helmet", (EnchantmentNames.Protection, 4)), 1));

        var result = PlayerDamage.ApplyCore(player, fx.Players, DamageSource.Lava, 10f, 100);

        Assert.Contains(DamageStage.Protection, result.Breakdown!.Steps.Select(s => s.Stage));
        Assert.InRange(20f - player.Health, 7.0f, 8.9f); // the helmet's point, then 12..20 %
    }

    [Fact]
    public void Sharpness_adds_to_any_target_and_smite_and_bane_only_to_theirs()
    {
        var fx = new IntentTestFixture();
        var sword = Enchanted(fx, "minecraft:iron_sword",
            (EnchantmentNames.Sharpness, 2), (EnchantmentNames.Smite, 1), (EnchantmentNames.BaneOfArthropods, 3));

        Assert.Equal(2.5f, EnchantmentEffects.MeleeBonus(sword, []));
        Assert.Equal(5f, EnchantmentEffects.MeleeBonus(sword, ["undead", "monster"]));
        Assert.Equal(10f, EnchantmentEffects.MeleeBonus(sword, ["arthropod"]));
        Assert.Equal(0f, EnchantmentEffects.MeleeBonus(StackId.FromItem(fx.Context.ItemPalette.Require("minecraft:iron_sword")), ["undead"]));
    }

    [Fact]
    public void A_player_with_a_sharp_sword_hits_harder_and_a_fire_aspect_one_sets_alight()
    {
        var fx = new IntentTestFixture();
        var attacker = fx.AddInGamePlayer("attacker");
        attacker.Inventory.Clear();
        Assert.True(attacker.Inventory.TrySet(0, Enchanted(fx, "minecraft:iron_sword", (EnchantmentNames.Sharpness, 4)), 1));
        attacker.SelectedHotbarSlot = 0;

        Assert.Equal(7f + 5f, PlayerMeleeDamage.Resolve(attacker, fx.Context.ItemPalette));
        Assert.Equal(160, EnchantmentEffects.FireAspectTicks(Enchanted(fx, "minecraft:iron_sword", (EnchantmentNames.FireAspect, 2))));
    }

    [Fact]
    public void Unbreaking_lets_a_point_of_wear_through_one_time_in_level_plus_one()
    {
        var fx = new IntentTestFixture();
        var pick = Enchanted(fx, "minecraft:iron_pickaxe", (EnchantmentNames.Unbreaking, 3));
        var random = new Random(9);

        var applied = EnchantmentEffects.WearAfterUnbreaking(pick, 4000, random);

        Assert.InRange(applied, 900, 1100); // a quarter
        Assert.Equal(7, EnchantmentEffects.WearAfterUnbreaking(StackId.FromItem(pick.Value), 7, random));
    }

    [Fact]
    public void Efficiency_speeds_up_an_effective_tool()
    {
        var fx = new IntentTestFixture();
        var plain = StackId.FromItem(fx.Context.ItemPalette.Require("minecraft:iron_pickaxe"));
        var fast = Enchanted(fx, "minecraft:iron_pickaxe", (EnchantmentNames.Efficiency, 5));

        var before = Blocks.BreakTicks(Blocks.Stone, plain);
        var after = Blocks.BreakTicks(Blocks.Stone, fast);

        Assert.True(after < before);
        // Iron's speed 6 plus 5² + 1: 32 against 6.
        Assert.Equal((int)Math.Ceiling(1.0 / (32.0 / 1.5 / 30.0)), after);
    }

    [Fact]
    public void Power_raises_the_arrows_damage_and_quick_charge_shortens_the_load()
    {
        var fx = new IntentTestFixture();
        Assert.Equal(2f + 3f, RangedWeaponSystem.WithPower(ProjectileConfig.PlayerArrow, 5).ImpactDamage!.Value.PowerMultiplier);
        Assert.Equal(ProjectileConfig.PlayerArrow, RangedWeaponSystem.WithPower(ProjectileConfig.PlayerArrow, 0));
        Assert.Equal(10, RangedWeapons.CrossbowChargeTicks(Enchanted(fx, RangedWeapons.Crossbow, (EnchantmentNames.QuickCharge, 3))));
    }
}
