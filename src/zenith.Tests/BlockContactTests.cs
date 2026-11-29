using System.Text;
using Xunit;
using Zenith.Gameplay.Survival;
using Zenith.Player;
using Zenith.World;

namespace Zenith.Tests;

/// <summary>
/// ADR §189: what touching a block does is data. A definition's <c>contact</c> says the burning time it sets, the damage it deals and how
/// often, why, where it applies and while which state holds; one step applies it to players and mobs.
/// </summary>
public sealed class BlockContactTests
{
    private const int X = 2, Y = 64, Z = 2;

    private static int Block(string name)
    {
        Assert.True(Blocks.TryGetDefaultRuntimeId(name, out var rid), name);
        return rid;
    }

    [Fact]
    public void A_campfire_hurts_while_lit_and_a_soul_campfire_hurts_more()
    {
        var campfire = Block("minecraft:campfire");
        var soul = Block("minecraft:soul_campfire");
        var lit = Assert.IsType<BlockContact>(Blocks.ContactOf(campfire));
        var soulLit = Assert.IsType<BlockContact>(Blocks.ContactOf(soul));
        Assert.Equal(1f, lit.Damage);
        Assert.Equal(2f, soulLit.Damage);
        Assert.Equal(ContactCause.Fire, soulLit.Cause);
        Assert.Equal(Burning.FireIgniteTicks, soulLit.IgniteTicks);
        Assert.Null(Blocks.ContactOf(Zenith.Gameplay.Inventory.CampfireType.WithExtinguished(soul, true)));
        Assert.Null(Blocks.ContactOf(Blocks.Stone));
    }

    [Fact]
    public void Contact_damage_falls_on_its_interval_from_the_block_the_feet_are_in()
    {
        var fx = new IntentTestFixture();
        fx.World.SetBlock(X, Y - 1, Z, Blocks.Stone);
        fx.World.SetBlock(X, Y, Z, Block("minecraft:soul_campfire"));

        Assert.True(Burning.TryContactDamage(fx.World, X + 0.5f, Y + 0.4375f, Z + 0.5f, 20, out var source, out var amount));
        Assert.Equal(DamageCause.Fire, source.Cause);
        Assert.Equal(2f, amount);
        Assert.False(Burning.TryContactDamage(fx.World, X + 0.5f, Y + 0.4375f, Z + 0.5f, 21, out _, out _));
        Assert.False(Burning.TryContactDamage(fx.World, X + 4.5f, Y, Z + 0.5f, 20, out _, out _));   // standing beside it
    }

    [Fact]
    public void A_player_in_a_soul_campfire_takes_its_damage()
    {
        var fx = new IntentTestFixture();
        fx.World.SetBlock(X, Y - 1, Z, Blocks.Stone);
        fx.World.SetBlock(X, Y, Z, Block("minecraft:soul_campfire"));
        var player = fx.AddInGamePlayer("standing", GameMode.Survival);
        (player.PositionX, player.PositionY, player.PositionZ) = (X + 0.5f, Y + 0.4375f, Z + 0.5f);
        var before = player.Health;

        var burning = new BurnSystem(fx.Players, fx.World);
        while (fx.Clock.CurrentTick % 10 != 9) fx.Clock.Advance();
        fx.Clock.Advance();   // a tick the contact damage falls on
        burning.Tick(fx.Clock, fx.Players.Online);

        Assert.True(player.BurnTicks > 0);                // set alight by the contact
        Assert.True(player.Health <= before - 2f, $"health {before} -> {player.Health}");
    }

    [Fact]
    public void A_bad_contact_row_is_refused()
    {
        static void Load(string row) => BlockDefinitionLoader.FromJsonStream(
            new MemoryStream(Encoding.UTF8.GetBytes("{\"blocks\":{\"minecraft:x\":{\"kind\":\"Cube\",\"contact\":" + row + "}}}")));

        Load("{\"damage\":1}");
        Assert.Throws<InvalidOperationException>(() => Load("{\"damage\":1,\"sting\":true}"));
        Assert.Throws<InvalidOperationException>(() => Load("{}"));
        Assert.Throws<InvalidOperationException>(() => Load("{\"damage\":1,\"cause\":\"cold\"}"));
        Assert.Throws<InvalidOperationException>(() => Load("{\"damage\":1,\"when\":{\"no_such_state\":true}}"));
        Assert.Throws<InvalidOperationException>(() => Load("{\"damage\":1,\"every\":0}"));
    }
}
