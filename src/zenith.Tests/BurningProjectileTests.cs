using Xunit;
using Zenith.Ecs;
using Zenith.Gameplay.Entities;
using Zenith.World;

namespace Zenith.Tests;

/// <summary>
/// ADR §189: a projectile carries fire. It is launched alight or catches fire flying through fire or lava, water puts it out, clients see
/// it burning, a body it hits catches fire, and the block it hits is offered to the block-hit handlers with its state.
/// </summary>
public sealed class BurningProjectileTests
{
    private const int Y = 64;

    private sealed class Recorder : IProjectileBlockHit
    {
        public List<(ProjectileHit Hit, int Block)> Hits { get; } = [];
        public void OnBlockHit(in ProjectileHit hit, int blockRuntimeId) => Hits.Add((hit, blockRuntimeId));
    }

    private static (IntentTestFixture Fx, ProjectileSystem System, Recorder Hits) Stage()
    {
        var fx = new IntentTestFixture();
        for (var x = 0; x < 12; x++) fx.World.SetBlock(x, Y - 1, 0, Blocks.Stone);
        var stores = new EntityRuntime();
        var system = new ProjectileSystem(fx.World, fx.Players, stores, new DamageDispatch(), new PlayerSpatialIndex(), new System.Random(3));
        var hits = new Recorder();
        system.AddBlockHitHandler(hits);
        return (fx, system, hits);
    }

    private static void Fly(IntentTestFixture fx, ProjectileSystem system, int ticks)
    {
        for (var i = 0; i < ticks; i++)
        {
            fx.Clock.Advance();
            system.Tick(fx.Clock, fx.Players.Online);
        }
    }

    // An arrow flying east along the row at y + 0.5 with no gravity, from x = 0.5.
    private static ProjectileConfig Level(bool onFire = false) => ProjectileConfig.Arrow with { Gravity = 0f, LaunchOnFire = onFire };

    [Fact]
    public void An_arrow_through_fire_catches_fire_and_the_block_it_hits_knows()
    {
        var (fx, system, hits) = Stage();
        fx.World.SetBlock(3, Y, 0, Blocks.Fire);
        fx.World.SetBlock(8, Y, 0, Blocks.Stone);
        var watcher = fx.AddInGamePlayer("watcher");
        var recorder = new RecordingClientChannel();
        watcher.AttachClient(recorder);

        Assert.True(system.TrySpawn(Level(), 999, 0.5f, Y + 0.5f, 0.5f, 0.5f, 0f, 0f, fx.Players.Online));
        Fly(fx, system, 30);

        var hit = Assert.Single(hits.Hits);
        Assert.True(hit.Hit.OnFire);
        Assert.Equal(Blocks.Stone, hit.Block);
        Assert.Equal((8, Y, 0), hit.Hit.HitBlock);
        Assert.Contains(recorder.Of("SendActorBurning"), args => (bool)args[1]!);
    }

    [Fact]
    public void A_burning_arrow_through_water_goes_out()
    {
        var (fx, system, hits) = Stage();
        Assert.True(Blocks.TryGetDefaultRuntimeId("minecraft:water", out var water));
        fx.World.SetBlock(3, Y, 0, water);
        fx.World.SetBlock(8, Y, 0, Blocks.Stone);

        Assert.True(system.TrySpawn(Level(onFire: true), 999, 0.5f, Y + 0.5f, 0.5f, 0.5f, 0f, 0f, fx.Players.Online));
        Fly(fx, system, 30);

        Assert.False(Assert.Single(hits.Hits).Hit.OnFire);
    }

    [Fact]
    public void An_arrow_launched_alight_sets_the_player_it_hits_alight()
    {
        var (fx, system, _) = Stage();
        var target = fx.AddInGamePlayer("target");
        (target.PositionX, target.PositionY, target.PositionZ) = (5.5f, Y, 0.5f);
        var spatial = new PlayerSpatialIndex();
        var stores = new EntityRuntime();
        var aimed = new ProjectileSystem(fx.World, fx.Players, stores, new DamageDispatch(), spatial, new System.Random(3));
        spatial.Rebuild(fx.Players.Online);

        Assert.True(aimed.TrySpawn(Level(onFire: true), 999, 0.5f, Y + 1f, 0.5f, 0.5f, 0f, 0f, fx.Players.Online));
        for (var i = 0; i < 20; i++)
        {
            fx.Clock.Advance();
            spatial.Rebuild(fx.Players.Online);
            aimed.Tick(fx.Clock, fx.Players.Online);
        }

        Assert.True(target.BurnTicks > 0);
    }

    [Fact]
    public void An_arrow_that_never_met_fire_does_not_burn()
    {
        var (fx, system, hits) = Stage();
        fx.World.SetBlock(8, Y, 0, Blocks.Stone);

        Assert.True(system.TrySpawn(Level(), 999, 0.5f, Y + 0.5f, 0.5f, 0.5f, 0f, 0f, fx.Players.Online));
        Fly(fx, system, 30);

        Assert.False(Assert.Single(hits.Hits).Hit.OnFire);
    }
}
