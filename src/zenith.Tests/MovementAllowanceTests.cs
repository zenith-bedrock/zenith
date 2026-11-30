using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Xunit;
using Zenith.Gameplay.Survival;
using Zenith.Player;
using Zenith.Server;
using Zenith.World;

namespace Zenith.Tests;

public sealed class MovementAllowanceTests
{
    private const int Floor = 99;
    private const int Level = 100;

    public MovementAllowanceTests() => Blocks.EnsureLoaded();

    private static async Task<IntentTestFixture> Stage(int? floorBlock = null)
    {
        var fx = new IntentTestFixture();
        var block = floorBlock ?? Blocks.Stone;
        await fx.World.GetOrCreateColumnAsync(0, 0);
        await fx.World.GetOrCreateColumnAsync(1, 0);
        for (var x = 0; x < 32; x++)
            for (var z = 0; z < 16; z++)
            {
                fx.World.SetBlock(x, Floor, z, block);
                for (var y = Level; y < Level + 8; y++)
                    fx.World.SetBlock(x, y, z, Blocks.Air);
            }

        return fx;
    }

    [Fact]
    public void Walking_surfaces_are_decided_once_per_block_family()
    {
        Assert.Equal(BlockSurface.Ice, Blocks.SurfaceOf(Blocks.Ice));
        Assert.True(Blocks.TryGetDefaultRuntimeId("minecraft:blue_ice", out var blueIce));
        Assert.Equal(BlockSurface.BlueIce, Blocks.SurfaceOf(blueIce));
        Assert.True(Blocks.TryGetDefaultRuntimeId("minecraft:soul_sand", out var soulSand));
        Assert.Equal(BlockSurface.SoulSand, Blocks.SurfaceOf(soulSand));
        Assert.Equal(BlockSurface.Normal, Blocks.SurfaceOf(Blocks.Stone));
    }

    [Fact]
    public async Task Movement_allowance_is_disabled_by_default()
    {
        var fx = await Stage();
        var player = fx.AddInGamePlayer("runner");
        var client = new RecordingClientChannel();
        player.AttachClient(client);
        player.PositionX = 2.5f;
        player.PositionY = Level;
        player.PositionZ = 4.5f;
        player.IsOnGround = true;

        var movement = new MovementSystem(fx.Players);
        player.Intents.SubmitMovementInput(new MovementInputState
        {
            HasValue = true,
            X = 10.5f,
            Y = Level,
            Z = 4.5f,
            OnGround = true,
            InputTick = 1,
        });
        fx.Clock.AdvanceBy(1);
        movement.Tick(fx.Clock, fx.Players.Online);

        Assert.Equal(10.5f, player.PositionX);
        Assert.Empty(client.Of("SendMovePlayerTeleport"));
        Assert.DoesNotContain(fx.Log.Lines, line => line.Contains("movement allowance", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Speed_two_sprinting_player_moves_freely_without_strikes_or_correction()
    {
        var fx = await Stage();
        var player = fx.AddInGamePlayer("swift");
        var client = new RecordingClientChannel();
        player.AttachClient(client);
        player.PositionX = 4.5f;
        player.PositionY = Level;
        player.PositionZ = 4.5f;
        player.IsOnGround = true;

        // Speed II (amplifier 1 => level 2 => +40% movement attribute => 0.14).
        Assert.True(player.Body.Give(EffectType.Speed, amplifier: 1, expiresAtTick: 1000, currentTick: 0));
        Assert.Equal(0.14f, player.Body.Attributes.Value(Attr.Movement), precision: 4);

        var movement = new MovementSystem(fx.Players, MovementAllowancePolicy.DefaultEnabled);
        for (var i = 1; i <= 10; i++)
        {
            player.Intents.SubmitMovementInput(new MovementInputState
            {
                HasValue = true,
                X = 4.5f + i * 0.40f,
                Y = Level,
                Z = 4.5f,
                OnGround = true,
                SprintStart = i == 1,
                InputTick = (ulong)i,
            });
            fx.Clock.AdvanceBy(1);
            movement.Tick(fx.Clock, fx.Players.Online);
        }

        Assert.Equal(8.5f, player.PositionX, precision: 3);
        Assert.False(player.AwaitingTeleport);
        Assert.Empty(client.Of("SendMovePlayerTeleport"));
        Assert.DoesNotContain(fx.Log.Lines, line => line.Contains("movement allowance", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Cheating_speed_logs_early_strikes_then_rubber_bands_to_pre_burst_anchor_on_third_strike()
    {
        var fx = await Stage();
        var player = fx.AddInGamePlayer("cheater");
        var peer = fx.AddInGamePlayer("observer");
        var client = new RecordingClientChannel();
        var peerClient = new RecordingClientChannel();
        player.AttachClient(client);
        peer.AttachClient(peerClient);

        player.PositionX = 4.5f;
        player.PositionY = Level;
        player.PositionZ = 4.5f;
        player.IsOnGround = true;

        var movement = new MovementSystem(fx.Players, MovementAllowancePolicy.DefaultEnabled);

        // Strike 1/3: logged, not yet rubber-banded.
        player.Intents.SubmitMovementInput(new MovementInputState
        {
            HasValue = true,
            X = 7.0f,
            Y = Level,
            Z = 4.5f,
            OnGround = true,
            InputTick = 1,
        });
        fx.Clock.AdvanceBy(1);
        movement.Tick(fx.Clock, fx.Players.Online);
        Assert.Equal(7.0f, player.PositionX);
        Assert.Empty(client.Of("SendMovePlayerTeleport"));
        Assert.Contains(fx.Log.Lines, line => line.Contains("strike 1/3", StringComparison.Ordinal));

        // Strike 2/3: logged, still within tolerance window before correction.
        player.Intents.SubmitMovementInput(new MovementInputState
        {
            HasValue = true,
            X = 9.5f,
            Y = Level,
            Z = 4.5f,
            OnGround = true,
            InputTick = 2,
        });
        fx.Clock.AdvanceBy(1);
        movement.Tick(fx.Clock, fx.Players.Online);
        Assert.Equal(9.5f, player.PositionX);
        Assert.Empty(client.Of("SendMovePlayerTeleport"));
        Assert.Contains(fx.Log.Lines, line => line.Contains("strike 2/3", StringComparison.Ordinal));

        // Strike 3/3: logs correction, snaps back to pre-burst anchor (4.5, Level, 4.5), awaits teleport ack.
        player.Intents.SubmitMovementInput(new MovementInputState
        {
            HasValue = true,
            X = 12.0f,
            Y = Level,
            Z = 4.5f,
            Pitch = 10f,
            Yaw = 90f,
            OnGround = true,
            InputTick = 3,
        });
        fx.Clock.AdvanceBy(1);
        movement.Tick(fx.Clock, fx.Players.Online);

        Assert.Equal(4.5f, player.PositionX);
        Assert.Equal(Level, player.PositionY);
        Assert.Equal(4.5f, player.PositionZ);
        Assert.True(player.AwaitingTeleport);
        Assert.Contains(fx.Log.Lines, line => line.Contains("strike 3/3, correcting", StringComparison.Ordinal));

        var teleports = client.Of("SendMovePlayerTeleport").ToList();
        Assert.Single(teleports);
        Assert.Equal(4.5f, (float)teleports[0][1]!);
        Assert.Equal((float)Level, (float)teleports[0][2]!);
        Assert.Equal(4.5f, (float)teleports[0][3]!);
        Assert.Equal(3UL, (ulong)teleports[0][7]!);

        // Unacknowledged follow-up packet is ignored until HandledTeleport arrives.
        player.Intents.SubmitMovementInput(new MovementInputState
        {
            HasValue = true,
            X = 14.5f,
            Y = Level,
            Z = 4.5f,
            OnGround = true,
            HandledTeleport = false,
            InputTick = 4,
        });
        fx.Clock.AdvanceBy(1);
        movement.Tick(fx.Clock, fx.Players.Online);
        Assert.Equal(4.5f, player.PositionX);
        Assert.True(player.AwaitingTeleport);

        // Acknowledging the teleport resumes normal movement.
        player.Intents.SubmitMovementInput(new MovementInputState
        {
            HasValue = true,
            X = 4.7f,
            Y = Level,
            Z = 4.5f,
            OnGround = true,
            HandledTeleport = true,
            InputTick = 5,
        });
        fx.Clock.AdvanceBy(1);
        movement.Tick(fx.Clock, fx.Players.Online);
        Assert.Equal(4.7f, player.PositionX, precision: 3);
        Assert.False(player.AwaitingTeleport);
    }

    [Fact]
    public async Task Single_transient_spike_decays_without_correction()
    {
        var fx = await Stage();
        var player = fx.AddInGamePlayer("jittery");
        var client = new RecordingClientChannel();
        player.AttachClient(client);
        player.PositionX = 4.5f;
        player.PositionY = Level;
        player.PositionZ = 4.5f;
        player.IsOnGround = true;

        var movement = new MovementSystem(fx.Players, MovementAllowancePolicy.DefaultEnabled);

        // One jitter burst => strike 1/3.
        player.Intents.SubmitMovementInput(new MovementInputState
        {
            HasValue = true,
            X = 6.5f,
            Y = Level,
            Z = 4.5f,
            OnGround = true,
            InputTick = 1,
        });
        fx.Clock.AdvanceBy(1);
        movement.Tick(fx.Clock, fx.Players.Online);
        Assert.Empty(client.Of("SendMovePlayerTeleport"));

        // Normal walking step decays strike 1 -> 0.
        player.Intents.SubmitMovementInput(new MovementInputState
        {
            HasValue = true,
            X = 6.7f,
            Y = Level,
            Z = 4.5f,
            OnGround = true,
            InputTick = 2,
        });
        fx.Clock.AdvanceBy(1);
        movement.Tick(fx.Clock, fx.Players.Online);

        // A later isolated spike starts back at strike 1/3 rather than escalating to 2/3.
        player.Intents.SubmitMovementInput(new MovementInputState
        {
            HasValue = true,
            X = 8.7f,
            Y = Level,
            Z = 4.5f,
            OnGround = true,
            InputTick = 3,
        });
        fx.Clock.AdvanceBy(1);
        movement.Tick(fx.Clock, fx.Players.Online);

        Assert.Empty(client.Of("SendMovePlayerTeleport"));
        Assert.Equal(2, fx.Log.Lines.Count(line => line.Contains("strike 1/3", StringComparison.Ordinal)));
        Assert.DoesNotContain(fx.Log.Lines, line => line.Contains("strike 2/3", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Blue_ice_soul_sand_water_knockback_and_creative_behave_as_expected()
    {
        var blueIce = (await Stage()).Context.BlockPalette.Require("minecraft:blue_ice");
        var fxIce = await Stage(blueIce);
        var skater = fxIce.AddInGamePlayer("skater");
        var skaterClient = new RecordingClientChannel();
        skater.AttachClient(skaterClient);
        skater.PositionX = 4.5f;
        skater.PositionY = Level;
        skater.PositionZ = 4.5f;
        skater.IsOnGround = true;
        skater.IsSprinting = true;

        var iceMovement = new MovementSystem(fxIce.Players, MovementAllowancePolicy.DefaultEnabled);
        skater.Intents.SubmitMovementInput(new MovementInputState
        {
            HasValue = true,
            X = 5.55f,
            Y = Level + 0.42f,
            Z = 4.5f,
            OnGround = false,
            InputTick = 1,
        });
        fxIce.Clock.AdvanceBy(1);
        iceMovement.Tick(fxIce.Clock, fxIce.Players.Online);
        Assert.Empty(skaterClient.Of("SendMovePlayerTeleport"));
        Assert.DoesNotContain(fxIce.Log.Lines, line => line.Contains("movement allowance", StringComparison.Ordinal));

        // Soul sand + Slowness shrinks the grounded horizontal budget relative to stone.
        var soulSand = fxIce.Context.BlockPalette.Require("minecraft:soul_sand");
        var fxSand = await Stage(soulSand);
        var walker = fxSand.AddInGamePlayer("walker");
        walker.PositionX = 4.5f;
        walker.PositionY = Level;
        walker.PositionZ = 4.5f;
        walker.IsOnGround = true;

        var stepInput = new MovementInputState
        {
            HasValue = true,
            X = 4.7f,
            Y = Level,
            Z = 4.5f,
            OnGround = true,
            InputTick = 1,
        };
        var sandAllowance = MovementAllowance.MaxHorizontalStep(walker, in stepInput, 0, 1);

        var fxStone = await Stage(Blocks.Stone);
        var stoneWalker = fxStone.AddInGamePlayer("stoneWalker");
        stoneWalker.PositionX = 4.5f;
        stoneWalker.PositionY = Level;
        stoneWalker.PositionZ = 4.5f;
        stoneWalker.IsOnGround = true;
        var stoneAllowance = MovementAllowance.MaxHorizontalStep(stoneWalker, in stepInput, 0, 1);
        Assert.True(sandAllowance < stoneAllowance, $"Expected soul sand ({sandAllowance}) < stone ({stoneAllowance}).");

        Assert.True(stoneWalker.Body.Give(EffectType.Slowness, amplifier: 1, expiresAtTick: 200, currentTick: 0));
        var slowedAllowance = MovementAllowance.MaxHorizontalStep(stoneWalker, in stepInput, 0, 1);
        Assert.True(slowedAllowance < stoneAllowance, $"Expected Slowness II ({slowedAllowance}) < base ({stoneAllowance}).");

        // Water swim + post-hit knockback + Creative flight all pass cleanly.
        fxStone.World.SetBlock(4, Level, 4, Blocks.Water);
        fxStone.World.SetBlock(5, Level, 4, Blocks.Water);
        var swimmer = fxStone.AddInGamePlayer("swimmer");
        swimmer.PositionX = 4.5f;
        swimmer.PositionY = Level;
        swimmer.PositionZ = 4.5f;
        swimmer.IsOnGround = false;
        var swimInput = new MovementInputState { HasValue = true, X = 4.85f, Y = Level, Z = 4.5f, OnGround = false, InputTick = 1 };
        Assert.True(MovementAllowance.MaxHorizontalStep(swimmer, in swimInput, 0, 1) > 0.35f);

        var hitPlayer = fxStone.AddInGamePlayer("hit");
        var hitClient = new RecordingClientChannel();
        hitPlayer.AttachClient(hitClient);
        hitPlayer.PositionX = 4.5f;
        hitPlayer.PositionY = Level;
        hitPlayer.PositionZ = 8.5f;
        hitPlayer.IsOnGround = true;
        _ = hitPlayer.Body.Health.Apply(DamageSource.Contact, 2f, currentTick: 10);

        var stoneMovement = new MovementSystem(fxStone.Players, MovementAllowancePolicy.DefaultEnabled);
        fxStone.Clock.AdvanceBy(12);
        hitPlayer.Intents.SubmitMovementInput(new MovementInputState
        {
            HasValue = true,
            X = 5.6f,
            Y = Level + 0.35f,
            Z = 8.5f,
            OnGround = false,
            InputTick = 1,
        });
        stoneMovement.Tick(fxStone.Clock, [hitPlayer]);
        Assert.Equal(5.6f, hitPlayer.PositionX, precision: 3);
        Assert.Empty(hitClient.Of("SendMovePlayerTeleport"));

        var creative = fxStone.AddInGamePlayer("builder", GameMode.Creative);
        var creativeClient = new RecordingClientChannel();
        creative.AttachClient(creativeClient);
        creative.PositionX = 4.5f;
        creative.PositionY = Level + 3f;
        creative.PositionZ = 4.5f;
        creative.Intents.SubmitMovementInput(new MovementInputState
        {
            HasValue = true,
            X = 12.5f,
            Y = Level + 3f,
            Z = 4.5f,
            OnGround = false,
            InputTick = 1,
        });
        fxStone.Clock.AdvanceBy(1);
        stoneMovement.Tick(fxStone.Clock, [creative]);
        Assert.Equal(12.5f, creative.PositionX);
        Assert.Empty(creativeClient.Of("SendMovePlayerTeleport"));
    }

    [Fact]
    public void Server_config_loads_and_validates_movement_section()
    {
        var path = Path.Combine(Path.GetTempPath(), $"zenith-movement-cfg-{Guid.NewGuid():N}.yml");
        try
        {
            File.WriteAllText(path, """
                server:
                  port: 19132
                  motd: MovementTest
                auth:
                  accept:
                    - xbox
                movement:
                  enforce-allowance: true
                  strikes-before-correction: 4
                  tolerance-multiplier: 1.5
                """);
            var loaded = ServerConfigLoader.LoadOrCreate(path);
            Assert.True(loaded.Movement.EnforceAllowance);
            Assert.Equal(4, loaded.Movement.StrikesBeforeCorrection);
            Assert.Equal(1.5f, loaded.Movement.ToleranceMultiplier, precision: 3);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }

        var invalidStrikes = new ServerConfig { Movement = new() { StrikesBeforeCorrection = 0 } };
        Assert.Contains("movement.strikes-before-correction",
            Assert.Throws<InvalidOperationException>(() => invalidStrikes.Validated()).Message);

        var invalidTolerance = new ServerConfig { Movement = new() { ToleranceMultiplier = 0.8f } };
        Assert.Contains("movement.tolerance-multiplier",
            Assert.Throws<InvalidOperationException>(() => invalidTolerance.Validated()).Message);
    }
}
