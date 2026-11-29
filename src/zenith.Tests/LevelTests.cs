using System.Reflection;
using Xunit;
using Zenith.World;

namespace Zenith.Tests;

/// <summary>ADR §192: the level holds the game rules, the difficulty and the weather; a dimension (World) holds none of them and knows its level.</summary>
public sealed class LevelTests
{
    [Fact]
    public void A_dimension_holds_no_level_wide_state()
    {
        var worldMembers = typeof(World.World).GetMembers(BindingFlags.Public | BindingFlags.Instance).Select(m => m.Name).ToHashSet();
        Assert.DoesNotContain("Rules", worldMembers);
        Assert.DoesNotContain("Difficulty", worldMembers);
        Assert.DoesNotContain("Weather", worldMembers);

        var levelMembers = typeof(Level).GetMembers(BindingFlags.Public | BindingFlags.Instance).Select(m => m.Name).ToHashSet();
        Assert.Contains("Rules", levelMembers);
        Assert.Contains("Difficulty", levelMembers);
        Assert.Contains("Weather", levelMembers);
    }

    [Fact]
    public void A_world_is_its_levels_overworld_and_a_player_and_the_server_share_that_level()
    {
        var fx = new IntentTestFixture();
        var player = fx.AddInGamePlayer("leveled");

        Assert.Same(fx.World, fx.World.Level.Overworld);
        Assert.Same(fx.World, player.World);
        Assert.Same(fx.World.Level, player.Level);
        Assert.Same(fx.World.Level, fx.Context.Level);
    }

    [Fact]
    public void A_level_takes_one_overworld()
    {
        var world = new World.World(new InMemoryChunkStorage());
        Assert.Throws<InvalidOperationException>(() => new World.World(new InMemoryChunkStorage(), level: world.Level));
    }
}
