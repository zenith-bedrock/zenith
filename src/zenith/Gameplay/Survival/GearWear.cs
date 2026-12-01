using Zenith.Player;
using Zenith.Gameplay.Inventory;
using Zenith.World;

namespace Zenith.Gameplay.Survival;

/// <summary>
/// What fighting does to the gear (plan 004 item 11): a weapon that lands a hit loses durability (1 for a sword or trident, 2 for
/// a tool used as one), and every armor piece loses max(1, damage / 4) when its wearer is hurt by an attack, fire or a blast.
/// Creative gear never wears. The pure rules live in <see cref="ItemWear"/>; this decides how much and writes it back.
/// </summary>
static class GearWear
{
    /// <summary>Wear a held item takes for one landed hit, from its BDS tags (ADR §186): 1 for a sword or trident, 2 for a digging tool, else 0.</summary>
    public static int HitWearOf(string itemName)
    {
        var items = VanillaItems.Current;
        if (items.HasTag(itemName, "minecraft:is_sword") || items.HasTag(itemName, "minecraft:is_trident")) return 1;
        return items.ToolOf(itemName).Kind is ToolKind.Pickaxe or ToolKind.Axe or ToolKind.Shovel or ToolKind.Hoe ? 2 : 0;
    }

    public static bool WearsArmorFor(DamageCause cause) =>
        cause is DamageCause.Melee or DamageCause.Projectile or DamageCause.Explosion or DamageCause.Fire or DamageCause.Lava;

    public static void WearHeldWeapon(Player.Player attacker)
    {
        if (attacker.GameMode == GameMode.Creative) return;
        var slot = attacker.SelectedHotbarSlot;
        var held = attacker.Inventory.Get(slot);
        if (held.IsEmpty || !held.Id.IsItem || !attacker.ItemPalette.TryGetName(held.Id.Value, out var name)) return;
        var wear = HitWearOf(name);
        if (wear == 0) return;

        var outcome = ItemWear.Apply(ItemDurability.Current, held, wear, out var after);
        if (outcome == ItemWear.Outcome.NotDurable) return;
        if (!attacker.Inventory.TrySet(slot, after.IsEmpty ? StackId.Empty : after.Id, after.IsEmpty ? 0 : after.Count)) return;
        attacker.Client.Inventory.SendInventoryContent(attacker.Inventory);
    }

    /// <summary>
    /// A shield that blocked a hit of <paramref name="damage"/> (ADR §227, Falcon's <c>_damageShield</c>): 1 + floor(damage) when the
    /// hit was at least <see cref="ShieldSystem.MinDurabilityDamage"/>, the main hand's shield first, then the offhand's. Not in Creative.
    /// </summary>
    public static void WearShield(Player.Player holder, float damage)
    {
        if (damage < ShieldSystem.MinDurabilityDamage || holder.GameMode == GameMode.Creative) return;
        var wear = 1 + (int)MathF.Floor(damage);
        var slot = holder.SelectedHotbarSlot;
        var held = holder.Inventory.Get(slot);
        if (ShieldSystem.IsShield(holder, held))
        {
            if (ItemWear.Apply(ItemDurability.Current, held, wear, out var after) == ItemWear.Outcome.NotDurable) return;
            if (!holder.Inventory.TrySet(slot, after.IsEmpty ? StackId.Empty : after.Id, after.IsEmpty ? 0 : after.Count)) return;
            holder.Client.Inventory.SendInventoryContent(holder.Inventory);
            return;
        }

        var offhand = holder.Inventory.Offhand;
        if (!ShieldSystem.IsShield(holder, offhand)) return;
        if (ItemWear.Apply(ItemDurability.Current, offhand, wear, out var worn) == ItemWear.Outcome.NotDurable) return;
        if (!holder.Inventory.TrySetOffhand(worn.IsEmpty ? StackId.Empty : worn.Id, worn.IsEmpty ? 0 : worn.Count)) return;
        holder.Client.Inventory.SendOffhandContent(holder.Inventory);
    }

    public static void WearArmor(Player.Player wearer, float damage)
    {
        if (wearer.GameMode == GameMode.Creative) return;
        var wear = Math.Max(1, (int)MathF.Floor(damage / 4f));
        var changed = false;
        for (var slot = 0; slot < PlayerInventory.ArmorSize; slot++)
        {
            var piece = wearer.Inventory.GetArmor(slot);
            if (piece.IsEmpty) continue;
            if (ItemWear.Apply(ItemDurability.Current, piece, wear, out var after) == ItemWear.Outcome.NotDurable) continue;
            changed |= wearer.Inventory.TrySetArmor(slot, after.IsEmpty ? StackId.Empty : after.Id, after.IsEmpty ? 0 : after.Count);
        }

        if (changed) wearer.Client.Inventory.SendArmorContent(wearer.Inventory);
    }
}
