namespace Zenith.World;

/// <summary>
/// Rails (ADR §404), as Falcon's <c>BaseRailBlock</c> reads BDS: a rail stands on a solid block, and when placed it joins the rails
/// beside it (on its level, one up or one down) that are not already joined at both ends, turning them toward itself. Its
/// <c>rail_direction</c> is one of ten shapes: two straight, four ascending (rising toward the named side) and four curves. Only the plain
/// rail curves; the powered, detector and activator rails take a straight shape instead. A rail never reshapes afterwards on its own:
/// as in BDS, only a placement next to it turns it.
/// </summary>
sealed class RailShape : BlockShape
{
    public const int NorthSouth = 0;
    public const int EastWest = 1;
    public const int AscendingEast = 2;
    public const int AscendingWest = 3;
    public const int AscendingNorth = 4;
    public const int AscendingSouth = 5;
    public const int CurvedSouthEast = 6;
    public const int CurvedSouthWest = 7;
    public const int CurvedNorthWest = 8;
    public const int CurvedNorthEast = 9;

    // Falcon's RedstoneFace numbering: the comparison "the highest face" in the placement rule depends on it.
    private const int None = -1;
    private const int North = 2;
    private const int South = 3;
    private const int West = 4;
    private const int East = 5;

    private enum Kind : byte { Straight, Ascending, Curved }

    private readonly record struct Orientation(int First, int Second, int Ascending, Kind Shape);

    private static readonly Orientation[] Orientations =
    [
        new(North, South, None, Kind.Straight),
        new(East, West, None, Kind.Straight),
        new(East, West, East, Kind.Ascending),
        new(East, West, West, Kind.Ascending),
        new(North, South, North, Kind.Ascending),
        new(North, South, South, Kind.Ascending),
        new(South, East, None, Kind.Curved),
        new(South, West, None, Kind.Curved),
        new(North, West, None, Kind.Curved),
        new(North, East, None, Kind.Curved),
    ];

    private static readonly int[] HorizontalFaces = [South, East, West, North];

    public override IReadOnlyList<StateKey> RequiredKeys => [StateKeys.RailDirection];

    /// <summary>The rail's shape, 0..9; a malformed one reads as north-south, as Falcon's <c>orientationOf</c>.</summary>
    public static int DirectionOf(int runtimeId)
    {
        var direction = States.Int(runtimeId, StateKeys.RailDirection);
        return direction is >= 0 and <= 9 ? direction : NorthSouth;
    }

    public static bool IsRail(int runtimeId) => Blocks.Catalog.KindOf(runtimeId) == BlockKind.Rail;

    public static bool IsAscending(int direction) => direction is >= AscendingEast and <= AscendingSouth;

    /// <summary>The plain rail, the only one that curves (Falcon's <c>isAbstract</c>).</summary>
    public static bool CanCurve(int runtimeId) => States.FamilyOf(runtimeId)?.Name == "minecraft:rail";

    /// <summary>A rail stands on a solid block (Falcon's <c>canPlaceAt</c>; the cauldron it also allows is not a block Zenith has).</summary>
    public override bool CanExist(World world, int x, int y, int z, int runtimeId) => IsSolid(world.GetBlock(x, y - 1, z));

    public override void OnPlaced(World world, int x, int y, int z, int runtimeId, List<BlockWrite> extra)
    {
        var placing = new Placing(world, extra);
        var direction = placing.Orient(x, y, z, CanCurve(runtimeId));
        if (direction is { } chosen && States.TrySet(ref runtimeId, StateKeys.RailDirection, chosen))
            extra.Add(new BlockWrite(x, y, z, runtimeId));
    }

    private static (int X, int Z) Offset(int face) => face switch
    {
        North => (0, -1),
        South => (0, 1),
        West => (-1, 0),
        _ => (1, 0),
    };

    private static int Opposite(int face) => face switch
    {
        North => South,
        South => North,
        West => East,
        _ => West,
    };

    private static bool ConnectsTo(int direction, int face) =>
        Orientations[direction].First == face || Orientations[direction].Second == face;

    private static int Straight(int face) => face is East or West ? EastWest : NorthSouth;

    private static int AscendingToward(int face) => face switch
    {
        North => AscendingNorth,
        South => AscendingSouth,
        West => AscendingWest,
        _ => AscendingEast,
    };

    private static int CurveJoining(int first, int second)
    {
        foreach (var candidate in (ReadOnlySpan<int>)[CurvedSouthEast, CurvedSouthWest, CurvedNorthWest, CurvedNorthEast])
            if (ConnectsTo(candidate, first) && ConnectsTo(candidate, second)) return candidate;
        return CurvedSouthEast;
    }

    private static int StraightOrCurveJoining(int first, int second)
    {
        foreach (var candidate in (ReadOnlySpan<int>)[NorthSouth, EastWest, CurvedSouthEast, CurvedSouthWest, CurvedNorthWest, CurvedNorthEast])
            if (ConnectsTo(candidate, first) && ConnectsTo(candidate, second)) return candidate;
        return NorthSouth;
    }

    private readonly record struct Neighbour(int X, int Y, int Z, int RuntimeId, int Direction, int Face);

    /// <summary>
    /// One placement's reasoning, over the world as it is plus the rail turns this placement has decided so far: Falcon writes each turn
    /// at once and later steps read it, so the pending turns are read back the same way before they are committed.
    /// </summary>
    private sealed class Placing(World world, List<BlockWrite> writes)
    {
        private int Read(int x, int y, int z)
        {
            for (var i = writes.Count - 1; i >= 0; i--)
                if (writes[i].X == x && writes[i].Y == y && writes[i].Z == z) return writes[i].BlockRuntimeId;
            return world.GetBlock(x, y, z);
        }

        private void Turn(Neighbour rail, int direction)
        {
            var id = Read(rail.X, rail.Y, rail.Z);
            if (DirectionOf(id) == direction || !States.TrySet(ref id, StateKeys.RailDirection, direction)) return;
            writes.Add(new BlockWrite(rail.X, rail.Y, rail.Z, id));
        }

        private int DirectionAt(Neighbour rail) => DirectionOf(Read(rail.X, rail.Y, rail.Z));

        /// <summary>The rails on the given sides of the cell, on its level, one up or one down (Falcon's <c>railsAround</c>).</summary>
        private List<Neighbour> RailsAround(int x, int y, int z, ReadOnlySpan<int> faces)
        {
            var result = new List<Neighbour>();
            foreach (var face in faces)
            {
                var (dx, dz) = Offset(face);
                foreach (var dy in (ReadOnlySpan<int>)[0, 1, -1])
                {
                    var (nx, ny, nz) = (x + dx, y + dy, z + dz);
                    var id = Read(nx, ny, nz);
                    if (!IsRail(id) || result.Exists(r => r.X == nx && r.Y == ny && r.Z == nz)) continue;
                    result.Add(new Neighbour(nx, ny, nz, id, DirectionOf(id), face));
                }
            }
            return result;
        }

        /// <summary>The rails a rail of <paramref name="direction"/> at the cell is joined to: they lead back to it (Falcon's <c>railsConnected</c>).</summary>
        private List<Neighbour> RailsConnected(int x, int y, int z, int direction)
        {
            var orientation = Orientations[direction];
            var around = RailsAround(x, y, z, [orientation.First, orientation.Second]);
            return around.FindAll(r => ConnectsTo(r.Direction, Opposite(r.Face)));
        }

        /// <summary>Joins the new rail to one neighbour on <paramref name="face"/>, turning that neighbour; returns the new rail's shape.</summary>
        private int ConnectSingle(int x, int y, Neighbour other, int face)
        {
            var delta = y - other.Y;
            var opposite = Opposite(face);
            var otherDirection = DirectionAt(other);
            var connected = RailsConnected(other.X, other.Y, other.Z, otherDirection);
            var mine = delta == -1 ? AscendingToward(face) : Straight(face);

            if (connected.Count == 0)
            {
                Turn(other, delta == 1 ? AscendingToward(opposite) : Straight(face));
                return mine;
            }

            if (connected.Count == 1)
            {
                var faceConnected = connected[0].Face;
                if (CanCurve(other.RuntimeId) && faceConnected != face)
                {
                    Turn(other, CurveJoining(opposite, faceConnected));
                    return mine;
                }

                if (faceConnected == face)
                {
                    if (Orientations[otherDirection].Shape != Kind.Ascending)
                        Turn(other, delta == 1 ? AscendingToward(opposite) : Straight(face));
                    return mine;
                }

                if (ConnectsTo(otherDirection, North) && ConnectsTo(otherDirection, South))
                {
                    Turn(other, delta == 1 ? AscendingToward(opposite) : Straight(face));
                    return mine;
                }
            }

            return NorthSouth;
        }

        private int ConnectPair(int x, int y, Neighbour first, int firstFace, Neighbour second, int secondFace)
        {
            ConnectSingle(x, y, first, firstFace);
            ConnectSingle(x, y, second, secondFace);
            if (Opposite(firstFace) == secondFace)
            {
                if (y - first.Y == -1) return AscendingToward(firstFace);
                if (y - second.Y == -1) return AscendingToward(secondFace);
            }
            return StraightOrCurveJoining(firstFace, secondFace);
        }

        /// <summary>The new rail's shape (Falcon's <c>onPlacing</c>); null keeps the held state when no neighbour wants joining.</summary>
        public int? Orient(int x, int y, int z, bool curves)
        {
            var affected = RailsAround(x, y, z, HorizontalFaces)
                .FindAll(r => RailsConnected(r.X, r.Y, r.Z, r.Direction).Count != 2);
            if (affected.Count == 0) return null;

            Neighbour? ByFace(int face)
            {
                var index = affected.FindIndex(r => r.Face == face);
                return index < 0 ? null : affected[index];
            }

            var distinctFaces = 0;
            foreach (var face in HorizontalFaces)
                if (ByFace(face) is not null) distinctFaces++;

            int direction;
            if (affected.Count == 1)
            {
                direction = ConnectSingle(x, y, affected[0], affected[0].Face);
            }
            else if (distinctFaces == 4)
            {
                var (firstFace, secondFace) = curves ? (South, East) : (East, West);
                direction = ConnectPair(x, y, ByFace(firstFace)!.Value, firstFace, ByFace(secondFace)!.Value, secondFace);
            }
            else if (curves)
            {
                int firstFace = None, secondFace = None;
                if (distinctFaces == 2)
                {
                    foreach (var face in HorizontalFaces)
                    {
                        if (ByFace(face) is null) continue;
                        if (firstFace == None) firstFace = face;
                        else if (secondFace == None) secondFace = face;
                    }
                }
                else
                {
                    foreach (var candidate in (ReadOnlySpan<int>)[CurvedSouthEast, CurvedNorthEast, CurvedSouthWest])
                    {
                        var orientation = Orientations[candidate];
                        if (ByFace(orientation.First) is null || ByFace(orientation.Second) is null) continue;
                        (firstFace, secondFace) = (orientation.First, orientation.Second);
                        break;
                    }
                }

                direction = firstFace != None && secondFace != None
                    ? ConnectPair(x, y, ByFace(firstFace)!.Value, firstFace, ByFace(secondFace)!.Value, secondFace)
                    : ConnectSingle(x, y, affected[0], affected[0].Face);
            }
            else
            {
                var face = affected[0].Face;
                foreach (var rail in affected)
                    if (rail.Face > face) face = rail.Face;
                var opposite = Opposite(face);
                direction = ByFace(opposite) is { } across
                    ? ConnectPair(x, y, ByFace(face)!.Value, face, across, opposite)
                    : ConnectSingle(x, y, ByFace(face)!.Value, face);
            }

            if (!curves && Orientations[direction].Shape == Kind.Curved) direction = NorthSouth;
            return direction;
        }
    }
}
