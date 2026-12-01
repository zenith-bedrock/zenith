using Zenith.Player;
using Zenith.World;

namespace Zenith.Gameplay.Inventory;

/// <summary>
/// The rules a bow and a crossbow share (ADR §401, after Falcon's <c>RangedWeaponHelpers</c>): which items they are, where the ammunition
/// is, how a draw turns into force, and who spends ammunition. Pure rules over a player's inventory; the ranged-weapon step decides when.
/// </summary>
static class RangedWeapons
{
    public const string Bow = "minecraft:bow";
    public const string Crossbow = "minecraft:crossbow";

    /// <summary>A crossbow loads after this many ticks of use (Falcon's <c>CROSSBOW_LOAD_TICKS</c>, ADR §403).</summary>
    public const int CrossbowLoadTicks = 25;

    /// <summary>A loaded crossbow fires only after this many ticks have passed since it loaded (Falcon's <c>CROSSBOW_FIRE_DELAY_TICKS</c>).</summary>
    public const int CrossbowFireDelayTicks = 5;

    /// <summary>Wear a crossbow takes when it loads (Falcon's <c>damagePlayerHeldItem(player, 2)</c> in <c>onUsingTick</c>).</summary>
    public const int CrossbowWearPerLoad = 2;

    /// <summary>Quick Charge takes this many ticks off the load a level (Falcon's <c>CROSSBOW_QUICK_CHARGE_TICKS</c>, ADR §406).</summary>
    public const int QuickChargeTicksPerLevel = 5;

    /// <summary>A multishot crossbow's side arrows leave this many degrees off the middle one (Falcon's <c>MULTISHOT_SPREAD_DEGREES</c>).</summary>
    public const float MultishotSpreadDegrees = 10f;

    /// <summary>Ticks a crossbow takes to load: 25, five fewer a level of Quick Charge (Falcon's <c>getChargeTicks</c>).</summary>
    public static int CrossbowChargeTicks(StackId crossbow) =>
        Math.Max(0, CrossbowLoadTicks - ItemEnchantments.LevelOf(crossbow, EnchantmentNames.QuickCharge) * QuickChargeTicksPerLevel);

    /// <summary>The offhand, as an ammunition slot: Falcon's <c>OFFHAND_SLOT</c>, one past the inventory.</summary>
    public const int OffhandSlot = PlayerInventory.FullInventorySize;

    /// <summary>A bow released before this many ticks shoots nothing (Falcon's <c>BOW_MINIMUM_TICKS</c>).</summary>
    public const int BowMinimumTicks = 3;

    /// <summary>A draw weaker than this shoots nothing.</summary>
    public const float MinimumDraw = 0.1f;

    /// <summary>Wear a bow takes per shot.</summary>
    public const int BowWearPerShot = 1;

    public static bool IsBow(ItemPalette palette, StackId stack) =>
        stack.IsItem && palette.TryGetName(stack.Value, out var name) && name == Bow;

    public static bool IsCrossbow(ItemPalette palette, StackId stack) =>
        stack.IsItem && palette.TryGetName(stack.Value, out var name) && name == Crossbow;

    public static bool IsRangedWeapon(ItemPalette palette, StackId stack) => IsBow(palette, stack) || IsCrossbow(palette, stack);

    public static bool IsArrow(ItemPalette palette, StackId stack) =>
        stack.IsItem && palette.TryGetName(stack.Value, out var name) && name == ItemNames.Arrow;

    /// <summary>Survival spends arrows and wears the weapon; Creative does neither (Falcon's <c>hasFiniteResources</c>).</summary>
    public static bool HasFiniteResources(Player.Player player) => player.GameMode != GameMode.Creative;

    /// <summary>
    /// The ammunition a shot takes: the offhand's arrows first, then the inventory's in slot order (plain or tipped); -1 when there is
    /// none.
    /// </summary>
    public static int FindArrowSlot(Player.Player player)
    {
        var inventory = player.Inventory;
        if (inventory.Offhand is { IsEmpty: false, Count: > 0 } offhand && IsArrow(player.ItemPalette, offhand.Id)) return OffhandSlot;
        for (var slot = 0; slot < PlayerInventory.FullInventorySize; slot++)
            if (inventory.Get(slot) is { IsEmpty: false, Count: > 0 } stack && IsArrow(player.ItemPalette, stack.Id))
                return slot;
        return -1;
    }

    public static InventorySlot ArrowAt(Player.Player player, int slot) =>
        slot == OffhandSlot ? player.Inventory.Offhand : player.Inventory.Get(slot);

    /// <summary>Takes one arrow from <paramref name="slot"/> and tells the client; false when the slot no longer holds one.</summary>
    public static bool TryConsumeArrow(Player.Player player, int slot)
    {
        var arrow = ArrowAt(player, slot);
        if (arrow.IsEmpty || arrow.Count <= 0 || !IsArrow(player.ItemPalette, arrow.Id)) return false;
        if (slot == OffhandSlot)
        {
            var left = arrow.Count - 1;
            if (!player.Inventory.TrySetOffhand(left == 0 ? StackId.Empty : arrow.Id, left)) return false;
            player.Client.Inventory.SendOffhandContent(player.Inventory);
            return true;
        }

        if (!player.Inventory.TryConsumeOne(slot)) return false;
        player.Client.Inventory.SendInventoryContent(player.Inventory);
        return true;
    }

    /// <summary>
    /// A bow's draw force after <paramref name="ticks"/> of drawing: <c>min((t² + 2t) / 3, 1)</c> with t in seconds (Falcon's
    /// <c>chargeForce</c>), so a full draw takes 20 ticks.
    /// </summary>
    public static float DrawForce(long ticks)
    {
        var seconds = ticks / 20f;
        return MathF.Min((seconds * seconds + seconds * 2f) / 3f, 1f);
    }
}
