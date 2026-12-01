using Xunit;
using Zenith.Gameplay.Survival;

namespace Zenith.Tests;

/// <summary>
/// ADR §219: a death drops min(100, 7 × level) experience as orbs and clears it, unless keepInventory keeps it; a first join, a
/// respawn and StartGame all use the world spawn.
/// </summary>
public sealed class DeathAndSpawnRulesTests
{
    private static void Kill(IntentTestFixture fx, Player.Player player) =>
        PlayerDamage.ApplyCore(player, fx.Players, DamageSource.Void, 1000f, fx.Clock.CurrentTick).Conclude(fx.Players.Online);

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 7)]
    [InlineData(10, 70)]
    [InlineData(14, 98)]
    [InlineData(15, 100)]
    [InlineData(30, 100)]
    public void A_death_drops_seven_points_a_level_at_most_a_hundred(int level, int points) =>
        Assert.Equal(points, PlayerDamageResult.DeathExperience(level));

    [Fact]
    public void A_death_leaves_its_experience_as_orbs_and_clears_it()
    {
        var fx = new IntentTestFixture().OpenField();
        var player = fx.AddInGamePlayer("dying");
        player.SetExperience(10, 0);

        Kill(fx, player);

        Assert.True(player.IsDead);
        Assert.Equal(0, player.ExperienceLevel);
        Assert.Equal(70, fx.World.ExperienceOrbs.Active.Sum(orb => orb.Value));
    }

    [Fact]
    public void KeepInventory_keeps_the_experience_too()
    {
        var fx = new IntentTestFixture().OpenField();
        Assert.True(fx.World.Level.Rules.TrySet("keepInventory", "true", out _));
        var player = fx.AddInGamePlayer("keeper");
        player.SetExperience(10, 3);

        Kill(fx, player);

        Assert.True(player.IsDead);
        Assert.Equal((10, 3), (player.ExperienceLevel, player.ExperiencePoints));
        Assert.Empty(fx.World.ExperienceOrbs.Active);
    }

    [Fact]
    public void The_world_spawn_is_the_centre_of_the_surface_block_at_the_origin()
    {
        var fx = new IntentTestFixture();
        var (x, y, z) = fx.World.SpawnBlock;
        Assert.Equal((0, fx.World.SampleSpawnFeetY(0, 0), 0), (x, y, z));
        Assert.Equal((0.5f, (float)y, 0.5f), fx.World.SpawnFeet);
    }
}
