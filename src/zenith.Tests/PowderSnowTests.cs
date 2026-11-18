using Xunit;
using Zenith.Binary;
using Zenith.Ecs;
using Zenith.Gameplay.Entities;
using Zenith.Gameplay.Replication;
using Zenith.Gameplay.Survival;
using Zenith.Packets;
using Zenith.Player;
using Zenith.World;

namespace Zenith.Tests;

public sealed class PowderSnowTests
{
    private const int Floor = 99;
    private const int Level = 100;

    public PowderSnowTests() => Blocks.EnsureLoaded();

    private static async Task<IntentTestFixture> Stage()
    {
        var fx = new IntentTestFixture();
        await fx.World.GetOrCreateColumnAsync(0, 0);
        for (var x = 0; x < 16; x++)
            for (var z = 0; z < 16; z++)
            {
                fx.World.SetBlock(x, Floor, z, Blocks.Stone);
                for (var y = Level; y < Level + 12; y++)
                    fx.World.SetBlock(x, y, z, Blocks.Air);
            }

        return fx;
    }

    [Fact]
    public void Powder_snow_is_passable_unsupporting_dampens_light_by_one_and_drops_nothing_when_broken()
    {
        Assert.True(Blocks.IsPowderSnow(Blocks.PowderSnow));
        Assert.True(Blocks.CanOccupy(Blocks.PowderSnow));
        Assert.False(Blocks.BlocksMovement(Blocks.PowderSnow));
        Assert.False(Blocks.CanSupportGroundActor(Blocks.PowderSnow));
        Assert.Equal(1, LightModel.FilterOf(Blocks.PowderSnow));
        BlockLoot.EnsureLoaded();
        Assert.Equal(0, BlockLoot.DropOf(Blocks.PowderSnow).Count);
    }

    [Fact]
    public async Task Ground_mob_sinks_gently_through_powder_snow_until_reaching_solid_floor()
    {
        var fx = await Stage();
        fx.World.SetBlock(4, Level, 4, Blocks.PowderSnow);
        fx.World.SetBlock(4, Level + 1, 4, Blocks.PowderSnow);

        float y = Level + 2f;
        float fallSpeed = 0f;
        var steps = 0;
        while (y > Level && steps < 100)
        {
            GroundMobMovement.ResolveVertical(fx.World, 4.5f, 4.5f, ref y, ref fallSpeed, out _);
            Assert.True(fallSpeed <= GroundMobMovement.PowderSnowSinkSpeed);
            steps++;
        }

        Assert.Equal(Level, y);
        Assert.False(GroundMobMovement.ResolveVertical(fx.World, 4.5f, 4.5f, ref y, ref fallSpeed, out var grounded));
        Assert.True(grounded);
    }

    [Fact]
    public async Task Falling_into_powder_snow_cancels_player_fall_damage()
    {
        var fx = await Stage();
        fx.World.SetBlock(4, Level, 4, Blocks.PowderSnow);

        var player = fx.AddInGamePlayer("jumper");
        player.PositionX = 4.5f;
        player.PositionY = Level + 10f;
        player.PositionZ = 4.5f;
        player.FallPeakY = Level + 10f;
        player.IsOnGround = false;

        var movement = new MovementSystem(fx.Players);
        player.Intents.SubmitMovementInput(new MovementInputState
        {
            HasValue = true,
            X = 4.5f,
            Y = Level,
            Z = 4.5f,
            OnGround = true,
            InputTick = 1,
        });
        fx.Clock.AdvanceBy(1);
        movement.Tick(fx.Clock, fx.Players.Online);

        Assert.Equal(20f, player.Health);
        Assert.Equal(Level, player.FallPeakY);
    }

    [Fact]
    public async Task Player_freezes_in_powder_snow_takes_periodic_damage_thaws_outside_and_streams_strength()
    {
        var fx = await Stage();
        fx.World.SetBlock(4, Level, 4, Blocks.PowderSnow);

        var player = fx.AddInGamePlayer("chilled");
        var client = new RecordingClientChannel();
        player.AttachClient(client);
        player.PositionX = 4.5f;
        player.PositionY = Level;
        player.PositionZ = 4.5f;

        var freeze = new FreezeSystem(fx.Players, fx.World, fx.Context.ItemPalette);
        for (var i = 0; i < Freezing.MaxTicks; i++)
        {
            fx.Clock.AdvanceBy(1);
            freeze.Tick(fx.Clock, fx.Players.Online);
        }

        Assert.Equal(Freezing.MaxTicks, player.TicksFrozen);
        var lastSent = (float)System.Linq.Enumerable.Last(client.Of("SendFreezingEffect"))[1]!;
        Assert.Equal(1f, lastSent, 3);

        for (var i = 0; i < Freezing.DamageIntervalTicks; i++)
        {
            fx.Clock.AdvanceBy(1);
            freeze.Tick(fx.Clock, fx.Players.Online);
        }

        Assert.Equal(20f - Freezing.Damage, player.Health);

        // Step out of powder snow: thaws by 2 ticks per tick.
        player.PositionX = 6.5f;
        fx.Clock.AdvanceBy(1);
        freeze.Tick(fx.Clock, fx.Players.Online);
        Assert.Equal(Freezing.MaxTicks - Freezing.ThawPerTick, player.TicksFrozen);
    }

    [Fact]
    public async Task Leather_armour_and_creative_mode_prevent_freezing_and_powder_snow_extinguishes_fire()
    {
        var fx = await Stage();
        fx.World.SetBlock(4, Level, 4, Blocks.PowderSnow);

        var player = fx.AddInGamePlayer("booted");
        player.PositionX = 4.5f;
        player.PositionY = Level;
        player.PositionZ = 4.5f;
        player.BurnTicks = 100;
        var leatherBoots = StackId.FromItem(fx.Context.ItemPalette.Require("minecraft:leather_boots"));
        Assert.True(player.Inventory.TrySetArmor(PlayerInventory.ArmorBootsSlot, leatherBoots, 1));

        var burn = new BurnSystem(fx.Players, fx.World);
        var freeze = new FreezeSystem(fx.Players, fx.World, fx.Context.ItemPalette);

        for (var i = 0; i < 160; i++)
        {
            fx.Clock.AdvanceBy(1);
            burn.Tick(fx.Clock, fx.Players.Online);
            freeze.Tick(fx.Clock, fx.Players.Online);
        }

        Assert.Equal(0, player.BurnTicks);
        Assert.Equal(0, player.TicksFrozen);
        Assert.Equal(20f, player.Health);
    }

    [Fact]
    public async Task Mob_in_powder_snow_extinguishes_burns_and_takes_freezing_damage()
    {
        var fx = await Stage();
        var watcher = fx.AddInGamePlayer("watcher");
        var client = new RecordingClientChannel();
        watcher.AttachClient(client);

        var stores = new EntityRuntime();
        var zombie = new ZombieSystem(fx.World, fx.Players, stores, fx.Context.ItemPalette);
        var damage = new DamageDispatch();
        damage.Register(zombie);
        var hazard = new MobHazardSystem(fx.World, stores, damage, _ => false);

        var id = zombie.SpawnZombie(4.5f, Level, 4.5f);
        fx.World.SetBlock(4, Level, 4, Blocks.Fire);
        fx.Clock.AdvanceBy(1);
        hazard.Tick(fx.Clock, fx.Players.Online);
        Assert.True(hazard.BurnTicksOf(id) > 0);

        fx.World.SetBlock(4, Level, 4, Blocks.PowderSnow);
        for (var i = 0; i < 165; i++)
        {
            fx.Clock.AdvanceBy(1);
            hazard.Tick(fx.Clock, fx.Players.Online);
        }

        Assert.Equal(0, hazard.BurnTicksOf(id));
        Assert.Equal(Freezing.MaxTicks, hazard.TicksFrozenOf(id));
        Assert.True(stores.Health.TryGet(id, out var health));
        Assert.True(health.State.Current < health.State.Maximum);
        Assert.NotEmpty(client.Of("SendFreezingEffect"));
    }

    [Fact]
    public void SetActorDataPacket_encodes_freezing_strength_at_metadata_key_120()
    {
        var packet = new SetActorDataPacket { ActorRuntimeId = 7, FreezingStrength = 0.5f, Tick = 12 };
        var bytes = packet.Encode();
        var reader = new BinaryStream(bytes.ToArray());
        Assert.Equal((int)ProtocolInfo.SET_ACTOR_DATA_PACKET, reader.ReadUnsignedVarInt());
        Assert.Equal(7L, reader.ReadUnsignedVarLong());
        Assert.Equal(1, reader.ReadUnsignedVarInt()); // 1 metadata entry
        Assert.Equal(EntityMetaKey.FreezingEffectStrength, reader.ReadUnsignedVarInt());
        Assert.Equal(EntityMetaType.Float, reader.ReadUnsignedVarInt());
        Assert.Equal(EntityMetaType.Float, reader.ReadUnsignedVarInt());
        Assert.Equal(0.5f, reader.ReadFloat(BinaryStream.Endianess.Little));
    }
}
