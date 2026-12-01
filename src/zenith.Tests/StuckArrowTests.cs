using Xunit;
using Zenith.Ecs;
using Zenith.Gameplay.Entities;
using Zenith.Gameplay.Inventory;
using Zenith.Gameplay.Survival;
using Zenith.Player;
using Zenith.World;

namespace Zenith.Tests;

/// <summary>ADR §402: an arrow sticks where it lands, quivers, falls when its block goes, expires, and is picked up.</summary>
public sealed class StuckArrowTests
{
    private const float Y = 100f;

    private sealed record Rig(IntentTestFixture Fx, ProjectileSystem Projectiles, PlayerSpatialIndex Spatial, StackId Arrow)
    {
        public void Tick(int ticks = 1)
        {
            for (var i = 0; i < ticks; i++)
            {
                Fx.Clock.Advance();
                Spatial.Rebuild(Fx.Players.Online);
                Projectiles.Tick(Fx.Clock, Fx.Players.Online);
            }
        }

        /// <summary>An arrow flying +X into the stone wall at x = 3.</summary>
        public EntityId ShootAtWall(ProjectileConfig config, long owner = 999)
        {
            Assert.True(Projectiles.TrySpawn(config, owner, 0.5f, Y + 0.5f, 0.5f, 1.5f, 0f, 0f, Fx.Players.Online));
            var id = Assert.Single(Projectiles.Projectiles);
            Tick(3);
            return id;
        }
    }

    private static Rig Build()
    {
        var fx = new IntentTestFixture();
        var stores = new EntityRuntime();
        var spatial = new PlayerSpatialIndex();
        var projectiles = new ProjectileSystem(fx.World, fx.Players, stores, new DamageDispatch(), spatial, new Random(1));
        fx.World.SetBlock(3, (int)Y, 0, Blocks.Stone);
        Assert.True(fx.Context.ItemPalette.TryGet(ItemNames.Arrow, out var arrowId));
        return new Rig(fx, projectiles, spatial, StackId.FromItem(arrowId));
    }

    private static ProjectileConfig PickableArrow(Rig rig) => ProjectileConfig.PlayerArrow with { Pickup = new InventorySlot(rig.Arrow, 1) };

    private static Player.Player Collector(Rig rig, string name, GameMode mode, float x)
    {
        var player = rig.Fx.AddInGamePlayer(name, mode);
        player.Inventory.Clear();
        (player.PositionX, player.PositionY, player.PositionZ) = (x, Y, 0.5f);
        return player;
    }

    [Fact]
    public void An_arrow_sticks_at_the_face_it_struck_and_quivers_for_the_packs_shake_time()
    {
        var rig = Build();
        var viewer = rig.Fx.AddInGamePlayer("viewer");
        (viewer.PositionX, viewer.PositionY, viewer.PositionZ) = (-20f, Y, 0.5f);
        var client = new RecordingClientChannel();
        viewer.AttachClient(client);

        var id = rig.ShootAtWall(PickableArrow(rig));

        Assert.True(rig.Projectiles.ProjectileStates.TryGet(id, out var state));
        Assert.True(state.Stuck);
        Assert.Equal((3, (int)Y, 0), (state.StuckX, state.StuckY, state.StuckZ));
        Assert.True(rig.Projectiles.Stores.Positions.TryGet(id, out var pos));
        Assert.Equal(3f, pos.X, 3);
        Assert.True(rig.Projectiles.Stores.Velocities.TryGet(id, out var velocity));
        Assert.Equal(default, velocity);
        var shake = Assert.Single(client.Of("SendArrowShake"));
        Assert.Equal(7, shake[1]); // the pack's 0.35 s
    }

    [Fact]
    public void A_survival_player_close_enough_picks_up_the_arrow_that_was_shot()
    {
        var rig = Build();
        rig.ShootAtWall(PickableArrow(rig));
        var collector = Collector(rig, "collector", GameMode.Survival, 2.2f);

        rig.Tick();

        Assert.Empty(rig.Projectiles.Projectiles);
        Assert.Equal(1, Enumerable.Range(0, PlayerInventory.FullInventorySize).Sum(s => collector.Inventory.Get(s).Id == rig.Arrow ? collector.Inventory.Get(s).Count : 0));
    }

    [Fact]
    public void A_player_out_of_reach_picks_up_nothing()
    {
        var rig = Build();
        rig.ShootAtWall(PickableArrow(rig));
        Collector(rig, "far", GameMode.Survival, -5f);

        rig.Tick();

        Assert.Single(rig.Projectiles.Projectiles);
    }

    [Fact]
    public void A_creative_shooters_arrow_is_left_to_survival_players_and_taken_by_creative_ones_for_nothing()
    {
        var rig = Build();
        rig.ShootAtWall(PickableArrow(rig) with { PickupCreativeOnly = true });
        var survivor = Collector(rig, "survivor", GameMode.Survival, 2.2f);
        rig.Tick();
        Assert.Single(rig.Projectiles.Projectiles);
        Assert.True(survivor.Inventory.Get(0).IsEmpty);

        var builder = Collector(rig, "builder", GameMode.Creative, 2.2f);
        rig.Tick();
        Assert.Empty(rig.Projectiles.Projectiles);
        Assert.True(builder.Inventory.Get(0).IsEmpty);
    }

    [Fact]
    public void A_mobs_arrow_gives_nothing_back()
    {
        var rig = Build();
        rig.ShootAtWall(ProjectileConfig.Arrow);
        Collector(rig, "collector", GameMode.Survival, 2.2f);

        rig.Tick();

        Assert.Single(rig.Projectiles.Projectiles);
    }

    [Fact]
    public void An_arrow_falls_again_when_its_block_goes()
    {
        var rig = Build();
        var id = rig.ShootAtWall(PickableArrow(rig));

        rig.Fx.World.SetBlock(3, (int)Y, 0, Blocks.Air);
        rig.Tick(3);

        Assert.True(rig.Projectiles.ProjectileStates.TryGet(id, out var state));
        Assert.False(state.Stuck);
        Assert.True(rig.Projectiles.Stores.Positions.TryGet(id, out var pos));
        Assert.True(pos.Y < Y + 0.5f);
    }

    [Fact]
    public void A_stuck_arrow_expires_after_a_minute()
    {
        var rig = Build();
        rig.ShootAtWall(PickableArrow(rig));

        rig.Tick(ProjectileSystem.StuckLifetimeTicks - 2);
        Assert.Single(rig.Projectiles.Projectiles);
        rig.Tick(2);
        Assert.Empty(rig.Projectiles.Projectiles);
    }
}
