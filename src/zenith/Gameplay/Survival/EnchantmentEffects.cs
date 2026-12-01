using Zenith.Player;
using Zenith.World;

namespace Zenith.Gameplay.Survival;

/// <summary>
/// What enchantments do to a hit, a weapon and a tool (ADR §406), as Falcon reads BDS: the protection family on worn armour
/// (<c>ArmorProtection</c>), the melee bonus of Sharpness, Smite and Bane of Arthropods (<c>Actor::getMeleeEnchantmentBonus</c>), Fire
/// Aspect, Unbreaking (<c>ItemDurability::_rollUnbreaking</c>) and Efficiency (<c>BlockActionHandler</c>'s dig speed). Pure rules over
/// stacks; the damage stages, the melee paths, the wear and the dig timing call them.
/// </summary>
static class EnchantmentEffects
{
    /// <summary>The enchantment protection factor is capped at 25, and what it takes at 20 × 4 %.</summary>
    private const float MaxProtectionFactor = 25f;
    private const int MaxScaledProtection = 20;
    private const float ReductionPerPoint = 0.04f;

    /// <summary>
    /// The hit after the worn armour's protection enchantments: each piece adds <c>floor((6 + level²) × modifier / 3)</c> for Protection
    /// (0.75, any hit), Fire Protection (1.25, fire and lava), Feather Falling (2.5, falls), Blast Protection (1.5, explosions) and
    /// Projectile Protection (1.5, projectiles); the total, capped at 25, is scaled by a random 50–100 %, rounded up, capped at 20, and takes
    /// 4 % a point. The void and starvation go around armour entirely, so around this too.
    /// </summary>
    public static float AfterProtection(Player.Player player, DamageSource source, float amount, Random random)
    {
        if (amount <= 0f || source.Cause is DamageCause.Void or DamageCause.Starve) return amount;
        var factor = 0;
        for (var slot = 0; slot < PlayerInventory.ArmorSize; slot++)
        {
            var piece = player.Inventory.GetArmor(slot);
            if (piece.IsEmpty || piece.Id.Data.TagBase64 is null) continue;
            factor += Factor(piece.Id, EnchantmentNames.Protection, 0.75f);
            if (source.Cause.IsFire()) factor += Factor(piece.Id, EnchantmentNames.FireProtection, 1.25f);
            if (source.Cause == DamageCause.Fall) factor += Factor(piece.Id, EnchantmentNames.FeatherFalling, 2.5f);
            if (source.Cause == DamageCause.Explosion) factor += Factor(piece.Id, EnchantmentNames.BlastProtection, 1.5f);
            if (source.Cause == DamageCause.Projectile) factor += Factor(piece.Id, EnchantmentNames.ProjectileProtection, 1.5f);
        }
        if (factor <= 0) return amount;

        var scaled = Math.Min((int)MathF.Ceiling(MathF.Min(factor, MaxProtectionFactor) * (50 + random.Next(51)) / 100f), MaxScaledProtection);
        return amount * MathF.Max(0f, 1f - scaled * ReductionPerPoint);

        static int Factor(StackId piece, string name, float modifier)
        {
            var level = ItemEnchantments.LevelOf(piece, name);
            return level <= 0 ? 0 : (int)MathF.Floor((6f + level * level) * modifier / 3f);
        }
    }

    /// <summary>
    /// A weapon's enchantment bonus on a target: 1.25 a level of Sharpness, plus 2.5 a level of Smite on the undead and of Bane of Arthropods
    /// on arthropods. It is added to the weapon's damage before Strength, Weakness and the critical bonus.
    /// </summary>
    public static float MeleeBonus(StackId weapon, IReadOnlyCollection<string> targetFamilies)
    {
        if (weapon.Data.TagBase64 is null) return 0f;
        var bonus = 1.25f * ItemEnchantments.LevelOf(weapon, EnchantmentNames.Sharpness);
        if (targetFamilies.Contains("undead")) bonus += 2.5f * ItemEnchantments.LevelOf(weapon, EnchantmentNames.Smite);
        if (targetFamilies.Contains("arthropod")) bonus += 2.5f * ItemEnchantments.LevelOf(weapon, EnchantmentNames.BaneOfArthropods);
        return bonus;
    }

    /// <summary>Ticks of fire a Fire Aspect weapon sets its target alight for: 4 seconds a level.</summary>
    public static int FireAspectTicks(StackId weapon) => ItemEnchantments.LevelOf(weapon, EnchantmentNames.FireAspect) * 4 * 20;

    /// <summary>
    /// The wear Unbreaking lets through: each point lands with a 1 in (level + 1) chance, rolled separately, for any durable item, armour
    /// included.
    /// </summary>
    public static int WearAfterUnbreaking(StackId stack, int amount, Random random)
    {
        var level = ItemEnchantments.LevelOf(stack, EnchantmentNames.Unbreaking);
        if (level <= 0) return amount;
        var applied = 0;
        for (var i = 0; i < amount; i++)
            if (random.Next(level + 1) == 0) applied++;
        return applied;
    }
}
