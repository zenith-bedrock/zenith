using Zenith.Gameplay.Runtime;
using Zenith.Player;
using Zenith.World;

namespace Zenith.Gameplay.Survival;

/// <summary>
/// Players in powder snow: builds <see cref="Player.Player.TicksFrozen"/> up to <see cref="Freezing.MaxTicks"/>, thaws outside it,
/// deals <see cref="DamageSource.Freezing"/> every two seconds at full freeze unless Creative or wearing any leather armour,
/// and broadcasts <c>FreezingEffectStrength</c> whenever the counter changes.
/// </summary>
[GameSystem("freezing")]
sealed class FreezeSystem(PlayerManager players, World.World world, ItemPalette itemPalette) : IGameSystem
{
    public void Tick(GameClock clock, IReadOnlyList<Player.Player> online)
    {
        foreach (var player in online)
        {
            if (!player.IsInGame || player.IsDead) continue;
            var before = player.TicksFrozen;
            if (player.GameMode == GameMode.Creative || player.BurnTicks > 0)
            {
                player.TicksFrozen = 0;
            }
            else
            {
                var inSnow = Freezing.InPowderSnowAt(world, player.PositionX, player.PositionY, player.PositionZ);
                if (inSnow || before > 0)
                {
                    var immune = ArmorItems.WearsAnyLeather(itemPalette, player.Inventory);
                    player.TicksFrozen = Freezing.Step(before, inSnow, immune, clock.CurrentTick, out var hurt);
                    if (hurt) PlayerDamage.ApplyCore(player, players, DamageSource.Freezing, Freezing.Damage, clock.CurrentTick).Conclude(online);
                }
            }

            if (before == player.TicksFrozen) continue;
            var strength = Freezing.StrengthOf(player.TicksFrozen);
            foreach (var peer in online)
                if (peer.IsInGame)
                    peer.Client.Entity.SendFreezingEffect((ulong)player.RuntimeId, strength);
        }
    }
}
