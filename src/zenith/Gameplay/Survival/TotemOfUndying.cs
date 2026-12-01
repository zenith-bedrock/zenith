using Zenith.Gameplay.Inventory;
using Zenith.World;
using Zenith.Player;

namespace Zenith.Gameplay.Survival;

/// <summary>
/// The totem of undying (ADR §222), as Falcon's TotemItem: a hit that would leave a player below one health, other than the void, is
/// taken by a totem in the offhand or, failing that, the main hand. The player keeps one health, stops burning, loses every effect and
/// gets Regeneration II for 40 seconds, Fire Resistance for 40 and Absorption II for 5. One totem is used up.
/// </summary>
static class TotemOfUndying
{
    public const string ItemName = "minecraft:totem_of_undying";

    public const int RegenerationTicks = 40 * 20;
    public const int FireResistanceTicks = 40 * 20;
    public const int AbsorptionTicks = 5 * 20;

    /// <summary>Whether <paramref name="amount"/> (after armour and resistance) would leave the player below one health, absorption counted.</summary>
    public static bool WouldBeFatal(Player.Player player, float amount) =>
        amount > 0f && player.Health + player.Body.Health.Absorption - amount < 1f;

    /// <summary>Uses up one totem the player holds, offhand first; false when they hold none.</summary>
    public static bool TryUse(Player.Player player)
    {
        var palette = player.ItemPalette;
        if (!palette.TryGet(ItemName, out var totemId)) return false;
        var totem = StackId.FromItem(totemId);
        var inventory = player.Inventory;

        var offhand = inventory.Offhand;
        if (!offhand.IsEmpty && offhand.Id == totem)
        {
            if (!inventory.TrySetOffhand(totem, offhand.Count - 1)) return false;
            return true;
        }

        var slot = player.SelectedHotbarSlot;
        var held = inventory.Get(slot);
        if (held.IsEmpty || held.Id != totem) return false;
        return inventory.TrySet(slot, totem, held.Count - 1);
    }

    /// <summary>What the totem does once it has been used, told to the player and everyone who sees them.</summary>
    public static void Apply(Player.Player player, PlayerManager players, ulong currentTick, IReadOnlyList<Player.Player> online)
    {
        var living = Living.OfPlayer(player, players);
        living.SetBurnTicks(0);
        living.TellBurning(online);
        EffectSystem.Clear(living, online);
        EffectSystem.Give(living, EffectType.Regeneration, 1, RegenerationTicks, currentTick, online);
        EffectSystem.Give(living, EffectType.FireResistance, 0, FireResistanceTicks, currentTick, online);
        EffectSystem.Give(living, EffectType.Absorption, 1, AbsorptionTicks, currentTick, online);

        var client = player.Client;
        client.Inventory.SendOffhandContent(player.Inventory);
        client.Inventory.SendInventoryContent(player.Inventory);
        client.Entity.SendPlayerAttributes(player);
        var rid = (ulong)player.RuntimeId;
        foreach (var peer in online)
        {
            if (!peer.IsInGame) continue;
            peer.Client.Entity.SendTotemUsed(rid);
            peer.Client.World.SendSoundCue(Zenith.Gameplay.Ports.SoundCue.TotemUsed, player.PositionX, player.PositionY, player.PositionZ);
        }
    }
}
