using System.Runtime.CompilerServices;

namespace Zenith.Gameplay.Entities;

/// <summary>One point a path walks to: the middle of a cell at feet height, or the target itself.</summary>
readonly record struct Waypoint(float X, float Y, float Z);

/// <summary>The waypoints of a path, stored inline so a mob's path lives in its component with no allocation (ADR §231).</summary>
[InlineArray(MobPath.Capacity)]
struct WaypointBuffer
{
    private Waypoint _first;
}

/// <summary>
/// A mob's current path (ADR §231): up to <see cref="Capacity"/> smoothed waypoints, the next one to walk to, and whether the last one
/// is the target's cell. A value type with inline storage, so following and replacing paths allocates nothing.
/// </summary>
struct MobPath
{
    /// <summary>Waypoints a path keeps; a longer route is cut there and planned again from its end.</summary>
    public const int Capacity = 16;

    private WaypointBuffer _points;

    public int Count { get; private set; }

    /// <summary>The index of the waypoint being walked to.</summary>
    public int Next { get; private set; }

    /// <summary>Whether the last waypoint is the target's cell (false for a partial path).</summary>
    public bool ReachesTarget { get; set; }

    public readonly bool IsDone => Next >= Count;

    public readonly Waypoint Current => _points[Next];

    public readonly Waypoint Last => _points[Count - 1];

    public readonly bool IsLast => Next == Count - 1;

    public readonly Waypoint this[int index] => _points[index];

    public void Clear()
    {
        Count = 0;
        Next = 0;
        ReachesTarget = false;
    }

    public void Add(float x, float y, float z)
    {
        if (Count >= Capacity) throw new InvalidOperationException("A path holds at most " + Capacity + " waypoints.");
        _points[Count++] = new Waypoint(x, y, z);
    }

    public void Advance() => Next++;
}
