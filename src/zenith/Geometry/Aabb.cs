namespace Zenith.Geometry;

/// <summary>
/// Axis-aligned bounding box (pure math). No Minecraft sizes — see <c>World.EntityHitboxes</c>.
/// </summary>
readonly struct Aabb
{
    public float MinX { get; }
    public float MinY { get; }
    public float MinZ { get; }
    public float MaxX { get; }
    public float MaxY { get; }
    public float MaxZ { get; }

    public Aabb(float minX, float minY, float minZ, float maxX, float maxY, float maxZ)
    {
        MinX = minX;
        MinY = minY;
        MinZ = minZ;
        MaxX = maxX;
        MaxY = maxY;
        MaxZ = maxZ;
    }

    public static Aabb FromMinMax(float minX, float minY, float minZ, float maxX, float maxY, float maxZ) =>
        new(minX, minY, minZ, maxX, maxY, maxZ);

    /// <summary>Box centered on <paramref name="cx"/>/<paramref name="cz"/>, bottom at <paramref name="feetY"/>.</summary>
    public static Aabb FromCenterSize(float cx, float feetY, float cz, float width, float height)
    {
        var half = width * 0.5f;
        return new Aabb(cx - half, feetY, cz - half, cx + half, feetY + height, cz + half);
    }

    public bool Intersects(in Aabb other) =>
        MinX < other.MaxX && MaxX > other.MinX &&
        MinY < other.MaxY && MaxY > other.MinY &&
        MinZ < other.MaxZ && MaxZ > other.MinZ;

    public bool Contains(float x, float y, float z) =>
        x >= MinX && x <= MaxX &&
        y >= MinY && y <= MaxY &&
        z >= MinZ && z <= MaxZ;

    /// <summary>Squared distance from a point to the nearest point in/on this box.</summary>
    public float DistanceSquaredTo(float x, float y, float z)
    {
        var dx = x - Math.Clamp(x, MinX, MaxX);
        var dy = y - Math.Clamp(y, MinY, MaxY);
        var dz = z - Math.Clamp(z, MinZ, MaxZ);
        return dx * dx + dy * dy + dz * dz;
    }

    /// <summary>Grows the box by <paramref name="x"/>/<paramref name="y"/>/<paramref name="z"/> on each side.</summary>
    public Aabb Expand(float x, float y, float z) =>
        new(MinX - x, MinY - y, MinZ - z, MaxX + x, MaxY + y, MaxZ + z);

    public Aabb Expand((float X, float Y, float Z) amount) =>
        Expand(amount.X, amount.Y, amount.Z);

    /// <summary>
    /// Where the segment from (<paramref name="x"/>, <paramref name="y"/>, <paramref name="z"/>) along (<paramref name="dx"/>,
    /// <paramref name="dy"/>, <paramref name="dz"/>) first touches this box, as a fraction 0..1 of the segment (the slab method); false
    /// when it does not. A start inside the box touches at 0.
    /// </summary>
    public bool TryClipSegment(float x, float y, float z, float dx, float dy, float dz, out float fraction)
    {
        var enter = 0f;
        var exit = 1f;
        fraction = 0f;
        if (!Slab(x, dx, MinX, MaxX, ref enter, ref exit) || !Slab(y, dy, MinY, MaxY, ref enter, ref exit) ||
            !Slab(z, dz, MinZ, MaxZ, ref enter, ref exit))
            return false;
        fraction = enter;
        return true;

        static bool Slab(float start, float delta, float min, float max, ref float enter, ref float exit)
        {
            if (MathF.Abs(delta) < 1e-7f) return start >= min && start <= max;
            var t1 = (min - start) / delta;
            var t2 = (max - start) / delta;
            if (t1 > t2) (t1, t2) = (t2, t1);
            enter = MathF.Max(enter, t1);
            exit = MathF.Min(exit, t2);
            return enter <= exit;
        }
    }
}
