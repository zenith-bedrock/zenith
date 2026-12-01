using Xunit;
using Zenith.Ecs;
using Zenith.Gameplay.Entities;
using Zenith.World;

namespace Zenith.Tests;

/// <summary>
/// ADR §216: a mob's reach and range are 3D, a new target must be in sight, and a melee hit needs sight too. The sight line is walked
/// cell by cell, so a one-block wall stops it, and a column that is not resident blocks it.
/// </summary>
public sealed class MobSightAndReachTests
{
    private const int Y = Blocks.FlatSpawnY;

    [Fact]
    public void A_clear_line_is_clear_and_one_solid_cell_blocks_it()
    {
        var fx = new IntentTestFixture().OpenField();
        Assert.True(LineOfSight.IsClear(fx.World, 0.5f, Y + 1.5f, 0.5f, 8.5f, Y + 1.5f, 3.5f));

        fx.World.SetBlock(4, Y + 1, 2, Blocks.Stone);
        Assert.False(LineOfSight.IsClear(fx.World, 0.5f, Y + 1.5f, 0.5f, 8.5f, Y + 1.5f, 3.5f));
    }

    [Fact]
    public void The_unknown_beyond_resident_columns_blocks_sight()
    {
        var fx = new IntentTestFixture().OpenField(radiusChunks: 0);
        Assert.False(LineOfSight.IsClear(fx.World, 8.5f, Y + 1.5f, 8.5f, 40.5f, Y + 1.5f, 8.5f));
    }

    [Fact]
    public void A_zombie_does_not_pick_a_player_it_cannot_see()
    {
        var fx = new IntentTestFixture().OpenField();
        var player = fx.AddInGamePlayer("hidden");
        player.PositionX = 0.5f;
        player.PositionY = Y;
        for (var z = -3; z <= 3; z++)
            for (var y = Y; y <= Y + 3; y++)
                fx.World.SetBlock(3, y, z, Blocks.Stone);

        var system = new ZombieSystem(fx.World, fx.Players, new EntityRuntime(), fx.Context.ItemPalette);
        var id = system.SpawnZombie(6.5f, Y, 0.5f);
        system.Tick(fx.Clock, fx.Players.Online);

        Assert.True(system.ZombieStates.TryGet(id, out var state));
        Assert.Null(state.TargetPlayerRuntimeId);
    }

    [Fact]
    public void A_zombie_cannot_hit_a_player_far_above_it()
    {
        var fx = new IntentTestFixture().OpenField();
        var player = fx.AddInGamePlayer("above");
        player.PositionX = 0.5f;
        player.PositionY = Y + 6; // standing on a pillar, horizontally inside reach
        player.PositionZ = 0.5f;

        var system = new ZombieSystem(fx.World, fx.Players, new EntityRuntime(), fx.Context.ItemPalette);
        system.SpawnZombie(1.2f, Y, 0.5f);
        for (var i = 0; i < 40; i++)
        {
            fx.Clock.Advance();
            system.Tick(fx.Clock, fx.Players.Online);
        }

        Assert.Equal(Player.Player.DefaultMaxHealth, player.Health);
    }
}
