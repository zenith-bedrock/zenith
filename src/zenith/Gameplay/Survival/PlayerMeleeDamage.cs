using Zenith.Gameplay.Inventory;
using Zenith.World;

namespace Zenith.Gameplay.Survival;

/// <summary>Plain melee item damage; independent of the target species (ADR §159).</summary>
static class PlayerMeleeDamage
{
    /// <summary>
    /// A hit struck while falling (not on the ground, not in water, not riding, not blind) is critical and does half again as much. Falcon
    /// adds the Blindness rule (ADR §218).
    /// </summary>
    public const float CriticalMultiplier = 1.5f;

    public static bool IsCritical(Player.Player attacker) =>
        !attacker.IsOnGround && attacker.FallPeakY > attacker.PositionY && attacker.RidingEntityId is null &&
        SubmersionProbe.AtFeet(attacker) == FluidType.None && attacker.Effects.LevelOf(EffectType.Blindness) <= 0;

    /// <summary>
    /// The weapon's damage scaled by Strength and Weakness (ADR §218), plus its enchantment bonus on a target of
    /// <paramref name="targetFamilies"/> (ADR §406), then the critical bonus.
    /// </summary>
    public static float Resolve(Player.Player attacker, ItemPalette palette, IReadOnlyCollection<string>? targetFamilies = null) =>
        (Base(attacker, palette) * EffectRules.MeleeMultiplier(attacker) +
         EnchantmentEffects.MeleeBonus(attacker.Inventory.Get(attacker.SelectedHotbarSlot).Id, targetFamilies ?? []))
        * (IsCritical(attacker) ? CriticalMultiplier : 1f);

    private static float Base(Player.Player attacker, ItemPalette palette)
    {
        var stack = attacker.Inventory.Get(attacker.SelectedHotbarSlot);
        if (stack.IsEmpty || !stack.Id.IsItem || !palette.TryGetName(stack.Id.Value, out var name)) return 1;
        if (name == ItemNames.Trident) return 9;
        var bare = ItemNames.Bare(name);
        var separator = bare.LastIndexOf('_');
        if (separator < 0) return 1;
        var tier = bare[..separator] switch
        {
            "wooden" or "golden" => 5,
            "stone" or "copper" => 6,
            "iron" => 7,
            "diamond" => 8,
            "netherite" => 9,
            _ => 0
        };
        if (tier == 0) return 1;
        return bare[(separator + 1)..] switch
        {
            "sword" => tier,
            "axe" => tier - 1,
            "pickaxe" => tier - 2,
            "shovel" => tier - 3,
            _ => 1
        };
    }
}
