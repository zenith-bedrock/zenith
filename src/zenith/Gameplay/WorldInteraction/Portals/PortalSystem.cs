using Zenith.Gameplay.Policy;
using Zenith.Gameplay.Runtime;
using Zenith.Player;
using Zenith.World;

namespace Zenith.Gameplay.WorldInteraction.Portals;

/// <summary>
/// Carries players through portals (ADR §303), each tick, for every online player:
/// <list type="bullet">
/// <item>a client that finished loading a dimension is pinned and paired with its new neighbours (<see cref="DimensionTravel.Complete"/>);</item>
/// <item>a player standing in a nether portal for <see cref="NetherPortals.DelayTicks"/> (Creative: one tick) crosses between the
/// overworld and the Nether, landing at the nearest portal around the scaled position, or in a new one built there;</item>
/// <item>a player stepping into an end portal crosses to the End's obsidian platform, or from the End to the world spawn.</item>
/// </list>
/// The destination's columns are loaded off the loop before the crossing (the tick never waits on generation, ADR §183), held resident
/// meanwhile, and released once the player stands there. A crossing is followed by <see cref="NetherPortals.CooldownTicks"/> without one.
/// What a crossing builds (the destination's portal, the End's platform) asks the environment policies for every cell first, under
/// <see cref="EnvironmentCause.Portal"/>: one refused cell and nothing is built and the player stays where it is.
/// </summary>
[GameSystem("portals")]
sealed class PortalSystem(EnvironmentChangePolicies policies) : IGameSystem
{
    /// <summary>How far around a landing its columns are loaded first, in chunks.</summary>
    private const int LoadRadius = 1;

    private readonly Dictionary<Player.Player, Crossing> _crossings = new();
    private readonly List<Player.Player> _gone = new();

    private sealed class Crossing
    {
        public int Ticks;
        public ulong CooldownUntil;
        public Pending? Pending;
    }

    private enum Route : byte { NetherPortal, IntoEnd, OutOfEnd }

    private sealed record Pending(World.World Destination, Route Route, int X, int Y, int Z, List<(int X, int Z)> Columns);

    public void Tick(GameClock clock, IReadOnlyList<Player.Player> online)
    {
        ForgetDeparted(online);
        foreach (var player in online)
        {
            if (player.Intents.TryConsumeDimensionChangeDone() && player.AwaitingDimensionChange)
                DimensionTravel.Complete(player, online);
            if (!player.IsInGame || player.IsDead || player.AwaitingDimensionChange) continue;

            if (!_crossings.TryGetValue(player, out var crossing))
                _crossings[player] = crossing = new Crossing();

            if (crossing.Pending is { } pending)
            {
                TryFinish(player, crossing, pending, clock, online);
                continue;
            }

            Step(player, crossing, clock);
        }
    }

    /// <summary>Whether a crossing for <paramref name="player"/> is waiting on its destination's columns.</summary>
    internal bool IsCrossing(Player.Player player) => _crossings.TryGetValue(player, out var crossing) && crossing.Pending is not null;

    private void Step(Player.Player player, Crossing crossing, GameClock clock)
    {
        var world = player.World;
        var x = (int)MathF.Floor(player.PositionX);
        var y = (int)MathF.Floor(player.PositionY);
        var z = (int)MathF.Floor(player.PositionZ);
        var feet = world.GetBlock(x, y, z);
        var head = world.GetBlock(x, y + 1, z);
        if (clock.CurrentTick < crossing.CooldownUntil)
        {
            crossing.Ticks = 0;
            return;
        }

        if (feet == Blocks.EndPortal)
        {
            crossing.Ticks = 0;
            StartEnd(player, crossing, world);
            return;
        }

        if (!Blocks.IsNetherPortal(feet) && !Blocks.IsNetherPortal(head))
        {
            crossing.Ticks = 0;
            return;
        }

        crossing.Ticks++;
        if (crossing.Ticks < (player.GameMode == GameMode.Creative ? 1 : NetherPortals.DelayTicks)) return;
        crossing.Ticks = 0;
        StartNether(player, crossing, world, x, y, z);
    }

    private static void StartNether(Player.Player player, Crossing crossing, World.World world, int x, int y, int z)
    {
        var level = world.Level;
        var toNether = world.Dimension.WireId == World.Dimension.OverworldWireId;
        World.World? destination = toNether ? level.Nether : world.Dimension.WireId == World.Dimension.NetherWireId ? level.Overworld : null;
        if (destination is null) return;
        var (tx, tz) = NetherPortals.ScaledTarget(x, z, toNether);
        crossing.Pending = Load(destination, Route.NetherPortal, tx, y, tz);
    }

    private static void StartEnd(Player.Player player, Crossing crossing, World.World world)
    {
        var level = world.Level;
        if (world.Dimension.WireId == World.Dimension.EndWireId)
        {
            var (sx, sy, sz) = level.Overworld.SpawnBlock;
            crossing.Pending = Load(level.Overworld, Route.OutOfEnd, sx, sy, sz);
            return;
        }

        if (level.End is not { } end) return;
        crossing.Pending = Load(end, Route.IntoEnd, World.EndPlatform.X, World.EndPlatform.Y, World.EndPlatform.Z);
    }

    /// <summary>Holds the columns around the landing resident and asks for them off the loop.</summary>
    private static Pending Load(World.World destination, Route route, int x, int y, int z)
    {
        var columns = new List<(int X, int Z)>();
        var centerX = x >> 4;
        var centerZ = z >> 4;
        for (var dx = -LoadRadius; dx <= LoadRadius; dx++)
        for (var dz = -LoadRadius; dz <= LoadRadius; dz++)
        {
            var column = (centerX + dx, centerZ + dz);
            destination.ChunkResidency.Acquire(column.Item1, column.Item2);
            columns.Add(column);
            _ = destination.GetOrCreateColumnAsync(column.Item1, column.Item2).AsTask();
        }

        return new Pending(destination, route, x, y, z, columns);
    }

    private void TryFinish(Player.Player player, Crossing crossing, Pending pending, GameClock clock, IReadOnlyList<Player.Player> online)
    {
        var destination = pending.Destination;
        foreach (var (cx, cz) in pending.Columns)
            if (!destination.TryGetLoadedColumn(cx, cz, out _)) return;

        (float X, float Y, float Z) arrival;
        switch (pending.Route)
        {
            case Route.NetherPortal:
            {
                var toNether = destination.Dimension.WireId == World.Dimension.NetherWireId;
                if (NetherPortals.TryFindNearest(destination, pending.X, pending.Y, pending.Z, out var found))
                {
                    arrival = (found.X + 0.5f, found.Y, found.Z + 0.5f);
                }
                else
                {
                    var landing = NetherPortals.FindLanding(destination, pending.X, pending.Z, toNether);
                    var (writes, at) = NetherPortals.Build(destination, landing);
                    if (!Write(destination, writes, clock, online))
                    {
                        Abandon(crossing, pending, clock);
                        return;
                    }

                    arrival = at;
                }

                break;
            }
            case Route.IntoEnd:
                if (!Write(destination, EndPortals.Platform(), clock, online))
                {
                    Abandon(crossing, pending, clock);
                    return;
                }

                arrival = (pending.X + 0.5f, pending.Y, pending.Z + 0.5f);
                break;
            default:
                arrival = destination.SpawnFeet;
                break;
        }

        foreach (var (cx, cz) in pending.Columns) destination.ChunkResidency.Release(cx, cz);
        crossing.Pending = null;
        crossing.CooldownUntil = clock.CurrentTick + NetherPortals.CooldownTicks;
        DimensionTravel.Begin(player, destination, arrival.X, arrival.Y, arrival.Z, online);
    }

    /// <summary>
    /// Commits what a crossing builds and tells the players already there, once the environment policies allowed every cell; false, with
    /// nothing written, when one is refused.
    /// </summary>
    private bool Write(World.World world, List<(int X, int Y, int Z, int Block)> writes, GameClock clock, IReadOnlyList<Player.Player> online)
    {
        foreach (var (x, y, z, block) in writes)
        {
            var before = world.GetBlock(x, y, z);
            if (before != block && !policies.Allows(EnvironmentCause.Portal, clock.CurrentTick, x, y, z, before, block)) return false;
        }

        foreach (var (x, y, z, block) in writes)
        {
            if (world.GetBlock(x, y, z) == block || !world.TrySetBlock(x, y, z, block)) continue;
            foreach (var peer in online)
                if (peer.IsInGame && peer.IsIn(world)) peer.Client.World.SendUpdateBlock(x, y, z, block);
        }

        return true;
    }

    /// <summary>A crossing whose destination may not be built is dropped; the cooldown keeps it from being retried every tick.</summary>
    private static void Abandon(Crossing crossing, Pending pending, GameClock clock)
    {
        foreach (var (cx, cz) in pending.Columns) pending.Destination.ChunkResidency.Release(cx, cz);
        crossing.Pending = null;
        crossing.CooldownUntil = clock.CurrentTick + NetherPortals.CooldownTicks;
    }

    private void ForgetDeparted(IReadOnlyList<Player.Player> online)
    {
        _gone.Clear();
        foreach (var (player, crossing) in _crossings)
        {
            var present = false;
            foreach (var p in online)
                if (ReferenceEquals(p, player)) { present = true; break; }
            if (present) continue;
            if (crossing.Pending is { } pending)
                foreach (var (cx, cz) in pending.Columns) pending.Destination.ChunkResidency.Release(cx, cz);
            _gone.Add(player);
        }

        foreach (var player in _gone) _crossings.Remove(player);
    }
}

/// <summary>The End's arrival platform (ADR §303): a 5×5 of obsidian under y 50 with four cells of air above, as the game builds it.</summary>
static class EndPortals
{
    public static List<(int X, int Y, int Z, int Block)> Platform()
    {
        var writes = new List<(int X, int Y, int Z, int Block)>();
        for (var x = World.EndPlatform.X - 2; x <= World.EndPlatform.X + 2; x++)
        for (var z = World.EndPlatform.Z - 2; z <= World.EndPlatform.Z + 2; z++)
        {
            writes.Add((x, World.EndPlatform.Y - 1, z, Blocks.Obsidian));
            for (var y = World.EndPlatform.Y; y <= World.EndPlatform.Y + 3; y++) writes.Add((x, y, z, Blocks.Air));
        }

        return writes;
    }
}
