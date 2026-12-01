using Xunit;
using Zenith.Gameplay.Survival;
using Zenith.World;

namespace Zenith.Tests;

/// <summary>
/// ADR §222: a totem of undying (offhand first, then the main hand) takes a hit that would kill, except the void's: one health, no
/// fire, Regeneration II, Fire Resistance and Absorption II, one totem used, and everyone sees it.
/// </summary>
public sealed class TotemOfUndyingTests
{
    private static StackId Totem(IntentTestFixture fx) => StackId.FromItem(fx.Context.ItemPalette.Require(TotemOfUndying.ItemName));

    private static PlayerDamageResult Hit(IntentTestFixture fx, Player.Player player, DamageSource source, float amount)
    {
        var result = PlayerDamage.ApplyCore(player, fx.Players, source, amount, fx.Clock.CurrentTick);
        result.Conclude(fx.Players.Online);
        return result;
    }

    [Fact]
    public void A_totem_in_the_offhand_takes_a_fatal_hit()
    {
        var fx = new IntentTestFixture();
        var player = fx.AddInGamePlayer("lucky");
        var client = new RecordingClientChannel();
        player.AttachClient(client);
        Assert.True(player.Inventory.TrySetOffhand(Totem(fx), 1)); // a totem does not stack
        player.BurnTicks = 60;

        var result = Hit(fx, player, DamageSource.Generic, 100f);

        Assert.Equal(PlayerDamageOutcome.SavedByTotem, result.Outcome);
        Assert.False(player.IsDead);
        Assert.Equal(1f, player.Health);
        Assert.Equal(0, player.BurnTicks);
        Assert.True(player.Inventory.Offhand.IsEmpty); // used up
        Assert.Equal(2, player.Effects.LevelOf(EffectType.Regeneration));
        Assert.Equal(1, player.Effects.LevelOf(EffectType.FireResistance));
        Assert.Equal(2, player.Effects.LevelOf(EffectType.Absorption));
        Assert.Equal(1, client.Count("SendTotemUsed"));
    }

    [Fact]
    public void A_totem_in_the_main_hand_works_when_the_offhand_has_none()
    {
        var fx = new IntentTestFixture();
        var player = fx.AddInGamePlayer("holder");
        player.SelectedHotbarSlot = 3;
        Assert.True(player.Inventory.TrySet(3, Totem(fx), 1));

        Hit(fx, player, DamageSource.Generic, 100f);

        Assert.False(player.IsDead);
        Assert.True(player.Inventory.Get(3).IsEmpty);
    }

    [Fact]
    public void Without_a_totem_or_in_the_void_the_player_dies()
    {
        var fx = new IntentTestFixture();
        var bare = fx.AddInGamePlayer("bare");
        Hit(fx, bare, DamageSource.Generic, 100f);
        Assert.True(bare.IsDead);

        var falling = fx.AddInGamePlayer("falling");
        Assert.True(falling.Inventory.TrySetOffhand(Totem(fx), 1));
        var result = Hit(fx, falling, DamageSource.Void, 100f);
        Assert.Equal(PlayerDamageOutcome.Died, result.Outcome); // the void ignores the totem
        Assert.True(falling.IsDead);
    }

    [Fact]
    public void A_hit_that_leaves_one_health_does_not_use_the_totem()
    {
        var fx = new IntentTestFixture();
        var player = fx.AddInGamePlayer("close-call");
        Assert.True(player.Inventory.TrySetOffhand(Totem(fx), 1));

        Hit(fx, player, DamageSource.Generic, 19f);

        Assert.Equal(1f, player.Health);
        Assert.Equal(1, player.Inventory.Offhand.Count);
    }
}
