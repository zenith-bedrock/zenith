using Xunit;
using Zenith.Binary;
using Zenith.Gameplay.Entities;
using Zenith.Gameplay.Ports;
using Zenith.Gameplay.Survival;
using Zenith.Packets;
using Zenith.World;

namespace Zenith.Tests;

/// <summary>
/// ADR §227: a sneaking player with a shield raises it through a 2-tick transition; a raised shield blocks a hit from the front and the
/// player takes nothing; a hit of 3 or more wears it by 1 + floor(damage); a player's axe disables it for 100 ticks; attacking lowers it
/// for a moment.
/// </summary>
public sealed class ShieldTests
{
    private static StackId Shield(IntentTestFixture fx) => StackId.FromItem(fx.Context.ItemPalette.Require(ShieldSystem.ItemName));

    /// <summary>A player facing +Z (yaw 0), sneaking, with a shield in the offhand.</summary>
    private static (Player.Player Player, RecordingClientChannel Client) Guard(IntentTestFixture fx, bool withShield = true)
    {
        var player = fx.AddInGamePlayer("guard");
        var client = new RecordingClientChannel();
        player.AttachClient(client);
        player.Yaw = 0f;
        player.IsSneaking = true;
        if (withShield) Assert.True(player.Inventory.TrySetOffhand(Shield(fx), 1));
        return (player, client);
    }

    private static void TickShield(IntentTestFixture fx, int ticks)
    {
        var system = new ShieldSystem();
        for (var i = 0; i < ticks; i++)
        {
            system.Tick(fx.Clock, fx.Players.Online);
            fx.Clock.Advance();
        }
    }

    private static PlayerDamageResult Hit(IntentTestFixture fx, Player.Player target, Player.Player attacker, float amount, float fromZ, bool axe = false)
    {
        var result = PlayerDamage.ApplyCore(
            target, fx.Players, DamageSource.MeleeFrom(attacker.RuntimeId), amount, fx.Clock.CurrentTick, 0f, -fromZ,
            new HitOrigin(target.PositionX, target.PositionZ + fromZ, axe));
        result.Conclude(fx.Players.Online);
        return result;
    }

    [Fact]
    public void Sneaking_with_a_shield_raises_it_through_a_two_tick_transition()
    {
        var fx = new IntentTestFixture();
        var (player, client) = Guard(fx);

        TickShield(fx, 1);
        Assert.True(player.Shield.Blocking); // up at once, as BDS
        Assert.True(player.Shield.Transitioning);
        TickShield(fx, 1);
        Assert.True(player.Shield.Transitioning);
        TickShield(fx, 1);
        Assert.True(player.Shield.Blocking);
        Assert.False(player.Shield.Transitioning);

        var rid = (ulong)player.RuntimeId;
        var sent = client.Of("SendBlocking").ToList();
        Assert.Equal(2, sent.Count);
        Assert.Equal(new object?[] { rid, true, true }, sent[0]);
        Assert.Equal(new object?[] { rid, true, false }, sent[1]);

        player.IsSneaking = false;
        TickShield(fx, 1);
        Assert.False(player.Shield.Blocking);
        Assert.True(player.Shield.Transitioning);
    }

    [Fact]
    public void Without_a_shield_sneaking_raises_nothing()
    {
        var fx = new IntentTestFixture();
        var (player, client) = Guard(fx, withShield: false);

        TickShield(fx, 3);

        Assert.False(player.Shield.Blocking);
        Assert.Equal(0, client.Count("SendBlocking"));
    }

    [Fact]
    public void A_raised_shield_blocks_a_hit_from_the_front_and_the_player_takes_nothing()
    {
        var fx = new IntentTestFixture();
        var (player, client) = Guard(fx);
        var attacker = fx.AddInGamePlayer("attacker");
        TickShield(fx, 3);

        var result = Hit(fx, player, attacker, 5f, fromZ: 2f);

        Assert.Equal(PlayerDamageOutcome.Blocked, result.Outcome);
        Assert.Equal(20f, player.Health);
        Assert.Equal(new DamageStep(DamageStage.Shield, 5f, 0f), result.Breakdown!.Steps[^1]);
        Assert.Contains(client.Of("SendSoundCue"), args => (SoundCue)args[0]! == SoundCue.ShieldBlock);
        Assert.Equal(0, client.Count("SendPlayerAttributes")); // nothing changed to tell
    }

    [Fact]
    public void A_hit_from_behind_is_not_blocked()
    {
        var fx = new IntentTestFixture();
        var (player, _) = Guard(fx);
        var attacker = fx.AddInGamePlayer("sneaky");
        TickShield(fx, 3);

        var result = Hit(fx, player, attacker, 5f, fromZ: -2f);

        Assert.Equal(PlayerDamageOutcome.Hurt, result.Outcome);
        Assert.Equal(15f, player.Health);
        Assert.Null(result.Breakdown!.Of(DamageStage.Shield));
    }

    [Fact]
    public void A_blocked_hit_of_three_or_more_wears_the_shield_by_one_plus_its_damage()
    {
        var fx = new IntentTestFixture();
        var (player, _) = Guard(fx);
        var attacker = fx.AddInGamePlayer("hitter");
        TickShield(fx, 3);
        var shieldId = fx.Context.ItemPalette.Require(ShieldSystem.ItemName);

        Hit(fx, player, attacker, 2f, fromZ: 2f);
        Assert.Equal(0, player.Inventory.Offhand.Id.Damage); // below 3: no wear

        fx.Clock.AdvanceBy(20); // past the invulnerability window the first block opened
        Assert.Equal(PlayerDamageOutcome.Blocked, Hit(fx, player, attacker, 5.5f, fromZ: 2f).Outcome);
        Assert.Equal(StackId.FromItem(shieldId, damage: 6), player.Inventory.Offhand.Id);
    }

    [Fact]
    public void A_hit_the_invulnerability_window_ignores_is_not_blocked_and_wears_nothing()
    {
        var fx = new IntentTestFixture();
        var (player, client) = Guard(fx);
        var attacker = fx.AddInGamePlayer("spammer");
        TickShield(fx, 3);

        Assert.Equal(PlayerDamageOutcome.Blocked, Hit(fx, player, attacker, 5f, fromZ: 2f).Outcome);
        var second = Hit(fx, player, attacker, 4f, fromZ: 2f);

        Assert.Equal(PlayerDamageOutcome.NotApplied, second.Outcome);
        Assert.Equal(1, client.Count("SendSoundCue"));
        Assert.Equal(StackId.FromItem(fx.Context.ItemPalette.Require(ShieldSystem.ItemName), damage: 6), player.Inventory.Offhand.Id);
    }

    [Fact]
    public void A_players_axe_disables_the_shield_for_a_hundred_ticks_and_the_attacker_is_pushed_back()
    {
        var fx = new IntentTestFixture();
        var (player, client) = Guard(fx);
        var attacker = fx.AddInGamePlayer("woodcutter");
        var attackerClient = new RecordingClientChannel();
        attacker.AttachClient(attackerClient);
        attacker.PositionX = player.PositionX;
        attacker.PositionY = player.PositionY;
        attacker.PositionZ = player.PositionZ + 2f; // in front of the guard, within reach
        Assert.True(attacker.Inventory.TrySet(attacker.SelectedHotbarSlot, StackId.FromItem(fx.Context.ItemPalette.Require("minecraft:iron_axe")), 1));
        TickShield(fx, 3);

        var tick = fx.Clock.CurrentTick;
        attacker.Intents.SubmitAttackIntent(player.RuntimeId);
        new PlayerMeleeSystem(fx.Players, fx.Context.ItemPalette).Tick(fx.Clock, fx.Players.Online);

        Assert.Equal(20f, player.Health);
        Assert.False(player.Shield.Blocking);
        Assert.False(player.Shield.Transitioning);
        Assert.Equal(tick + ShieldSystem.DisableTicks, player.Shield.DisabledUntil);
        Assert.Equal(ShieldSystem.DisableTicks, (int)client.Of("SendShieldDisabled").Single()[0]!);
        var push = attackerClient.Of("SendKnockback").Single();
        Assert.Equal(ShieldSystem.KnockbackForce, (float)push[3]!, 3); // away from the guard: +Z
        Assert.Equal(ShieldSystem.KnockbackForce, (float)push[2]!, 3);

        TickShield(fx, ShieldSystem.DisableTicks); // the hit's tick and the 99 after it
        Assert.False(player.Shield.Blocking); // still disabled
        TickShield(fx, 1);
        Assert.True(player.Shield.Blocking); // up again, still sneaking
    }

    [Fact]
    public void Attacking_lowers_the_shield_and_it_comes_back_up_while_sneaking()
    {
        var fx = new IntentTestFixture();
        var (player, _) = Guard(fx);
        var dummy = fx.AddInGamePlayer("dummy");
        dummy.PositionX = player.PositionX;
        dummy.PositionY = player.PositionY;
        dummy.PositionZ = player.PositionZ + 2f;
        TickShield(fx, 3);
        Assert.True(player.Shield.Blocking);

        player.Intents.SubmitAttackIntent(dummy.RuntimeId);
        new PlayerMeleeSystem(fx.Players, fx.Context.ItemPalette).Tick(fx.Clock, fx.Players.Online);
        Assert.False(player.Shield.Blocking);
        Assert.True(player.Shield.Transitioning);

        // BDS: the attack's tick and the four after it keep it down; the fifth raises it again.
        TickShield(fx, 5);
        Assert.False(player.Shield.Blocking);
        Assert.False(player.Shield.Transitioning);
        TickShield(fx, 1);
        Assert.True(player.Shield.Blocking);
    }

    [Fact]
    public void The_shield_flags_go_in_the_second_flags_field()
    {
        Assert.Equal(1L << 8, EntityFlag.Bit2(EntityFlag.Blocking));
        Assert.Equal(1L << 9, EntityFlag.Bit2(EntityFlag.TransitionBlocking));

        var bytes = new SetActorDataPacket { ActorRuntimeId = 5, Flags2 = EntityMetadataWriter.BuildShieldFlags2(true, true) }.Encode().ToArray();
        var stream = new BinaryStream(bytes);
        Assert.Equal((int)ProtocolInfo.SET_ACTOR_DATA_PACKET, stream.ReadUnsignedVarInt());
        Assert.Equal(5L, stream.ReadUnsignedVarLong());
        Assert.Equal(1, stream.ReadUnsignedVarInt()); // one entry
        Assert.Equal(92, stream.ReadUnsignedVarInt()); // FLAGS_2
        Assert.Equal(EntityMetaType.Long, stream.ReadUnsignedVarInt());
        Assert.Equal(EntityMetaType.Long, stream.ReadUnsignedVarInt());
        Assert.Equal(0x300L, stream.ReadVarLong());
    }

    [Fact]
    public void The_item_cooldown_is_its_category_then_a_signed_varint()
    {
        var bytes = new PlayerStartItemCooldownPacket { ItemCategory = ShieldSystem.CooldownCategory, DurationTicks = 100 }.Encode().ToArray();
        var stream = new BinaryStream(bytes);
        Assert.Equal(176, stream.ReadUnsignedVarInt());
        Assert.Equal("shield", stream.ReadVarString());
        Assert.Equal(100, stream.ReadVarInt());
        Assert.True(stream.IsEndOfFile);
    }
}
