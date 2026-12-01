using Zenith.Ecs;
using Zenith.Gameplay.Runtime;
using Zenith.World;

namespace Zenith.Gameplay.Entities;

/// <summary>
/// What a mob's navigation keeps between ticks (ADR §231): its path, the target cell it was planned for, the re-path timer and the stuck
/// watch. A value type in the species navigator's own component store.
/// </summary>
struct NavigationState
{
    public MobPath Path;
    public bool HasPath;
    public bool HasGoal;
    public int GoalX, GoalY, GoalZ;
    /// <summary>The target moved to another cell while the re-path timer ran: plan again when it ends.</summary>
    public bool GoalMoved;
    public bool NeedsPath;
    public int RepathIn;
    public int StuckTicks;
    public int Repaths;
    public float LastX, LastY, LastZ;
    /// <summary>One more than the tick it last climbed: gravity does not pull a body holding on to a wall.</summary>
    public ulong ClimbedTick;
}

/// <summary>
/// A species' navigation (ADR §231): Falcon's <c>PathNavigation</c> with the re-path rules of its <c>MeleeAttackGoal</c>, walking the
/// body kinematically along a <see cref="PathFinder"/> path.
/// <list type="bullet">
/// <item><b>Planning:</b> a goal in a new cell plans at once if the re-path timer (4 to 11 ticks, the game's <c>min_path_time</c> and
/// <c>max_path_time</c>) has run out, else when it does; a mob whose path is done plans again when the timer runs out. A straight
/// walkable line to the goal is the whole path, with no search. A search needs one of the tick's searches; without one the mob keeps
/// walking its old path and tries next tick.</item>
/// <item><b>Unreachable:</b> a partial path that brings the mob less than a block nearer is dropped and the mob waits for the goal to
/// move (Falcon's <c>PARTIAL_PATH_MIN_GAIN</c>).</item>
/// <item><b>Following:</b> each tick a step toward the next waypoint; a waypoint within the step is reached. The step is the mover's
/// (step up one block, walk off a ledge and fall). A climber blocked against a wall below a higher waypoint climbs instead.</item>
/// <item><b>Stuck:</b> 40 ticks without moving plans again; after three such re-plans for the same goal the mob gives up until the goal
/// moves.</item>
/// </list>
/// </summary>
sealed class MobNavigator
{
    private const int MinRepathTicks = 4;
    private const int MaxRepathTicks = 11;
    private const int StuckTicks = 40;
    private const int MaxRepaths = 3;
    private const float StuckDistanceSquared = 1.0e-4f;
    private const float PartialPathMinGain = 1f;
    private const int DaytimeEnd = 12000;

    private readonly World.World _world;
    private readonly EntityRuntime _stores;
    private readonly GroundMobBody _body;
    private readonly PathFinder _finder;
    private readonly NavigationProfile _navigation;
    private readonly int _bodyCells;
    private readonly int _maxExpansions;
    private readonly Random _random;
    private readonly ComponentStore<NavigationState> _states;

    public MobNavigator(
        World.World world, EntityRuntime stores, GroundMobBody body, PathFinder finder, NavigationProfile navigation, int bodyCells,
        float followRange, Random random)
    {
        _world = world;
        _stores = stores;
        _body = body;
        _finder = finder;
        _navigation = navigation;
        _bodyCells = bodyCells;
        _maxExpansions = ExpansionsFor(followRange);
        _random = random;
        _states = new ComponentStore<NavigationState>(stores.Entities);
    }

    /// <summary>
    /// A search's node budget: sixteen nodes per block of follow range, as the Java edition sizes its searches (BDS's own number is not
    /// in the pack), at most the finder's node capacity.
    /// </summary>
    public static int ExpansionsFor(float followRange) => Math.Clamp((int)(followRange * 16f), 64, PathFinder.MaxNodes);

    public NavigationProfile Navigation => _navigation;

    /// <summary>A mob's navigation state, for tests and diagnostics.</summary>
    internal bool TryGetState(EntityId id, out NavigationState state) => _states.TryGet(id, out state);

    /// <summary>Whether the mob climbed this tick, so gravity leaves it on the wall.</summary>
    public bool ClimbedOn(EntityId id, ulong tick) => _states.TryGet(id, out var state) && state.ClimbedTick == tick + 1;

    /// <summary>Drops the path (a goal that stops the navigation, such as the creeper's swell).</summary>
    public void Stop(EntityId id)
    {
        if (!_states.Has(id)) return;
        ref var state = ref _states.GetRef(id);
        state.HasPath = false;
        state.HasGoal = false;
        state.NeedsPath = false;
    }

    /// <summary>
    /// One tick of moving toward (<paramref name="goalX"/>, <paramref name="goalY"/>, <paramref name="goalZ"/>), stopping while the body
    /// is within <paramref name="stopDistance"/> of it horizontally, at <paramref name="step"/> blocks a tick. Returns whether it moved.
    /// </summary>
    public bool MoveToward(EntityId id, float goalX, float goalY, float goalZ, float step, float stopDistance, GameClock clock)
    {
        if (!_stores.Positions.TryGet(id, out var pos)) return false;
        if (!_states.Has(id)) _states.Set(id, new NavigationState { LastX = pos.X, LastY = pos.Y, LastZ = pos.Z });
        ref var state = ref _states.GetRef(id);

        int cellX = Floor(goalX), cellY = Floor(goalY), cellZ = Floor(goalZ);
        var moved = !state.HasGoal || cellX != state.GoalX || cellY != state.GoalY || cellZ != state.GoalZ;
        if (state.RepathIn > 0) state.RepathIn--;
        if (moved)
        {
            state.HasGoal = true;
            (state.GoalX, state.GoalY, state.GoalZ) = (cellX, cellY, cellZ);
            state.Repaths = 0;
            state.StuckTicks = 0;
            if (state.RepathIn == 0 || !state.HasPath) state.NeedsPath = true;
            else state.GoalMoved = true;
        }
        else if (state.RepathIn == 0 && (state.GoalMoved || !state.HasPath || state.Path.IsDone) && state.Repaths <= MaxRepaths)
            state.NeedsPath = true;

        if (state.NeedsPath) Plan(ref state, pos, goalX, goalY, goalZ, clock);
        return Follow(id, ref state, pos, goalX, goalZ, step, stopDistance, clock.CurrentTick);
    }

    private void Plan(ref NavigationState state, Position pos, float goalX, float goalY, float goalZ, GameClock clock)
    {
        var request = new PathRequest(pos.X, pos.Y, pos.Z, goalX, goalY, goalZ, _navigation, _bodyCells,
            Blocks.FluidOf(_world.GetBlock(Floor(pos.X), Floor(pos.Y), Floor(pos.Z))) == FluidType.Water, AvoidsSunNow(clock, pos), _maxExpansions);

        if (_finder.IsWalkableLine(request))
        {
            state.Path.Clear();
            state.Path.Add(goalX, goalY, goalZ);
            state.Path.ReachesTarget = true;
            state.HasPath = true;
        }
        else
        {
            if (!_finder.TryReserveSearch(clock.CurrentTick)) return; // keep walking the old path; plan next tick
            state.HasPath = _finder.FindPath(request, ref state.Path);
            if (state.HasPath && !state.Path.ReachesTarget)
            {
                // Out of reach: a partial path that does not bring the mob a block nearer only sends it back and forth. Wait.
                var last = state.Path.Last;
                var here = MathF.Sqrt(DistanceSquared(pos.X, pos.Y, pos.Z, goalX, goalY, goalZ));
                var there = MathF.Sqrt(DistanceSquared(last.X, last.Y, last.Z, goalX, goalY, goalZ));
                if (there > here - PartialPathMinGain) state.HasPath = false;
            }
        }

        state.NeedsPath = false;
        state.GoalMoved = false;
        state.RepathIn = _random.Next(MinRepathTicks, MaxRepathTicks + 1);
        state.StuckTicks = 0;
        (state.LastX, state.LastY, state.LastZ) = (pos.X, pos.Y, pos.Z);
    }

    private bool Follow(EntityId id, ref NavigationState state, Position pos, float goalX, float goalZ, float step, float stopDistance, ulong tick)
    {
        if (!state.HasPath || state.Path.IsDone) return false;
        var toGoalX = goalX - pos.X;
        var toGoalZ = goalZ - pos.Z;
        var toGoal = MathF.Sqrt(toGoalX * toGoalX + toGoalZ * toGoalZ);
        if (toGoal <= stopDistance)
        {
            state.StuckTicks = 0;
            (state.LastX, state.LastY, state.LastZ) = (pos.X, pos.Y, pos.Z);
            return false;
        }

        var waypoint = state.Path.Current;
        var dx = waypoint.X - pos.X;
        var dz = waypoint.Z - pos.Z;
        var length = MathF.Sqrt(dx * dx + dz * dz);
        var distance = step;
        // The last stretch stops where the bodies touch.
        if (state.Path.IsLast && state.Path.ReachesTarget) distance = MathF.Min(distance, toGoal - stopDistance);
        var arrives = length <= distance;
        if (!arrives) distance = MathF.Min(distance, length);

        var moved = false;
        // A climber below its next waypoint holds on to the wall beside it and climbs first.
        if (_navigation.Climbs && waypoint.Y > pos.Y + 0.5f && _finder.CanClimbAt(pos.X, pos.Y, pos.Z, _bodyCells))
            moved = Climb(id, ref state, pos, MathF.Min(step, waypoint.Y - pos.Y), tick);
        else if (length > 0.0001f)
        {
            var nx = pos.X + dx / length * distance;
            var nz = pos.Z + dz / length * distance;
            moved = _body.TryMove(id, arrives ? waypoint.X : nx, arrives ? waypoint.Z : nz);
            if (moved) _body.TurnToward(id, dx, dz);
        }
        if (moved && arrives && waypoint.Y > pos.Y + 0.5f && _stores.Positions.TryGet(id, out var after) && after.Y < waypoint.Y - 0.5f)
            arrives = false; // over the waypoint's cell but still below it: not there yet

        if (arrives && moved || (length <= 0.0001f && pos.Y >= waypoint.Y - 0.5f)) state.Path.Advance();
        if (state.Path.IsDone && !state.Path.ReachesTarget) state.NeedsPath = state.RepathIn == 0;

        CheckStuck(ref state, id);
        return moved;
    }

    private bool Climb(EntityId id, ref NavigationState state, Position pos, float rise, ulong tick)
    {
        var y = pos.Y + rise;
        var feet = Floor(y);
        for (var cell = feet; cell < feet + _bodyCells; cell++)
            if (!Blocks.CanOccupy(_world.GetBlock(Floor(pos.X), cell, Floor(pos.Z)))) return false;
        ref var p = ref _stores.Positions.GetRef(id);
        p.Y = y;
        if (_stores.Velocities.Has(id)) _stores.Velocities.GetRef(id).Y = 0f;
        state.ClimbedTick = tick + 1; // offset by one so tick 0 is not the default
        return true;
    }

    private void CheckStuck(ref NavigationState state, EntityId id)
    {
        if (!_stores.Positions.TryGet(id, out var now)) return;
        var moved = DistanceSquared(now.X, now.Y, now.Z, state.LastX, state.LastY, state.LastZ);
        (state.LastX, state.LastY, state.LastZ) = (now.X, now.Y, now.Z);
        if (moved > StuckDistanceSquared)
        {
            state.StuckTicks = 0;
            return;
        }

        if (++state.StuckTicks < StuckTicks) return;
        state.StuckTicks = 0;
        if (++state.Repaths > MaxRepaths)
        {
            state.HasPath = false; // give up until the goal moves to another cell
            return;
        }
        state.NeedsPath = true;
        state.RepathIn = 0;
    }

    /// <summary>Falcon's <c>avoid_sun</c>: in daylight and clear weather, a body not already in the sun keeps out of it.</summary>
    private bool AvoidsSunNow(GameClock clock, Position pos) => AvoidsSun(_navigation, _world, clock.WorldTime, pos.X, pos.Y, pos.Z);

    /// <inheritdoc cref="AvoidsSunNow"/>
    public static bool AvoidsSun(NavigationProfile navigation, World.World world, int worldTime, float x, float y, float z) =>
        navigation.AvoidSun && ((worldTime % GameClock.DayLengthTicks) + GameClock.DayLengthTicks) % GameClock.DayLengthTicks < DaytimeEnd &&
        !world.Level.Weather.Raining && !LightModel.SeesSky(world, Floor(x), Floor(y), Floor(z));

    private static float DistanceSquared(float ax, float ay, float az, float bx, float by, float bz)
    {
        float dx = ax - bx, dy = ay - by, dz = az - bz;
        return dx * dx + dy * dy + dz * dz;
    }

    private static int Floor(float value) => (int)MathF.Floor(value);
}
