using Zenith.Gameplay.Runtime;
using Zenith.Player;

namespace Zenith.Gameplay.Survival;

/// <summary>Players on fire (plan 004 item 8): contact with fire or lava lights them, water puts them out, and the flames hurt once a second. Creative players never burn.</summary>
[GameSystem("burning")]
sealed class BurnSystem(PlayerManager players, World.World world) : IGameSystem
{
    /// <summary>Sets a player alight for at least <paramref name="ticks"/> (for example from a lightning strike), keeping single-writer ownership here.</summary>
    public static void Ignite(Player.Player player, int ticks, IReadOnlyList<Player.Player> online)
    {
        if (!player.IsInGame || player.IsDead || ticks <= 0) return;
        if (player.GameMode == GameMode.Creative || EffectRules.ImmuneToFire(player)) return;
        var before = player.BurnTicks;
        if (ticks <= before) return;
        player.BurnTicks = ticks;
        if (before > 0) return;
        RelayBurning(player, online);
    }

    /// <summary>Extinguishes a burning player (for example from a splashed water bottle).</summary>
    public static void Extinguish(Player.Player player, IReadOnlyList<Player.Player> online)
    {
        if (player.BurnTicks <= 0) return;
        player.BurnTicks = 0;
        RelayBurning(player, online);
    }

    public void Tick(GameClock clock, IReadOnlyList<Player.Player> online)
    {
        foreach (var player in online)
        {
            if (!player.IsInGame || player.IsDead) continue;
            var before = player.BurnTicks;
            if (player.GameMode == GameMode.Creative || EffectRules.ImmuneToFire(player))
                player.BurnTicks = 0;
            else
            {
                var contact = Burning.ContactAt(world, player.PositionX, player.PositionY, player.PositionZ, alight: before > 0);
                player.BurnTicks = Burning.Step(before, contact, clock.CurrentTick, out var hurt);
                if (hurt) PlayerDamage.ApplyCore(player, players, DamageSource.Fire, Burning.Damage, clock.CurrentTick).Conclude(online);
                // The block the player stands in (or on) may hurt by itself: a campfire, a soul campfire (ADR §189).
                if (!player.IsDead && Burning.TryContactDamage(world, player.PositionX, player.PositionY, player.PositionZ, clock.CurrentTick, out var source, out var amount))
                    PlayerDamage.ApplyCore(player, players, source, amount, clock.CurrentTick).Conclude(online);
            }

            if ((before > 0) == (player.BurnTicks > 0)) continue;
            RelayBurning(player, online);
        }
    }

    private static void RelayBurning(Player.Player player, IReadOnlyList<Player.Player> online)
    {
        foreach (var peer in online)
            if (peer.IsInGame)
                peer.Client.Entity.SendActorFlags(
                    (ulong)player.RuntimeId, player.IsSneaking, player.IsSprinting, player.FoodUse.HasValue, player.IsSwimming, player.BurnTicks > 0);
    }
}
