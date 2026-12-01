namespace Zenith.Gameplay.Runtime;

/// <summary>
/// Runs a system built for one dimension with only the online players standing in it (ADR §301). The inner system is unchanged: it acts
/// on the world it was built with, and everything it tells players goes to the list it is ticked with, so a player in another dimension
/// neither drives it nor hears from it. Not a scheduler: one inner system, one dimension, ticked in its registration slot.
/// </summary>
sealed class DimensionScopedSystem : IGameSystem
{
    private readonly List<Player.Player> _here = [];

    public DimensionScopedSystem(IGameSystem inner, World.World world)
    {
        ArgumentNullException.ThrowIfNull(inner);
        ArgumentNullException.ThrowIfNull(world);
        Inner = inner;
        World = world;
    }

    /// <summary>The system this one runs (composition tests list it by its type).</summary>
    public IGameSystem Inner { get; }

    /// <summary>The dimension the players are filtered to.</summary>
    public World.World World { get; }

    public void Tick(GameClock clock, IReadOnlyList<Player.Player> online)
    {
        _here.Clear();
        foreach (var player in online)
            if (player.IsIn(World)) _here.Add(player);
        Inner.Tick(clock, _here);
    }
}
