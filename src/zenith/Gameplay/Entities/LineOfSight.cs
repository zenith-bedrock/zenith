namespace Zenith.Gameplay.Entities;

/// <summary>
/// Whether a mob can see a point (ADR §216): every block cell the segment crosses, apart from the two it starts and ends in, must
/// let a body through (<see cref="World.Blocks.BlocksMovement"/>). The cells are walked exactly, voxel by voxel, so a thin wall
/// is never stepped over. A cell in a column that is not resident counts as blocking: a mob does not see through the unknown.
/// </summary>
static class LineOfSight
{
    /// <summary>Longest segment checked; a mob's sight never reaches further than its follow range, well under this.</summary>
    public const float MaxDistance = 64f;

    public static bool IsClear(World.World world, float x0, float y0, float z0, float x1, float y1, float z1)
    {
        var (dx, dy, dz) = (x1 - x0, y1 - y0, z1 - z0);
        var length = MathF.Sqrt(dx * dx + dy * dy + dz * dz);
        if (length > MaxDistance) return false;

        var (x, y, z) = ((int)MathF.Floor(x0), (int)MathF.Floor(y0), (int)MathF.Floor(z0));
        var (endX, endY, endZ) = ((int)MathF.Floor(x1), (int)MathF.Floor(y1), (int)MathF.Floor(z1));
        var (stepX, stepY, stepZ) = (Math.Sign(dx), Math.Sign(dy), Math.Sign(dz));

        // Distance along the segment (as a fraction 0..1) to the next cell boundary on each axis, and between boundaries.
        var tMaxX = Boundary(x0, dx, stepX);
        var tMaxY = Boundary(y0, dy, stepY);
        var tMaxZ = Boundary(z0, dz, stepZ);
        var tDeltaX = stepX == 0 ? float.PositiveInfinity : MathF.Abs(1f / dx);
        var tDeltaY = stepY == 0 ? float.PositiveInfinity : MathF.Abs(1f / dy);
        var tDeltaZ = stepZ == 0 ? float.PositiveInfinity : MathF.Abs(1f / dz);

        while (true)
        {
            if (tMaxX <= tMaxY && tMaxX <= tMaxZ)
            {
                if (tMaxX > 1f) return true;
                x += stepX;
                tMaxX += tDeltaX;
            }
            else if (tMaxY <= tMaxZ)
            {
                if (tMaxY > 1f) return true;
                y += stepY;
                tMaxY += tDeltaY;
            }
            else
            {
                if (tMaxZ > 1f) return true;
                z += stepZ;
                tMaxZ += tDeltaZ;
            }

            if (x == endX && y == endY && z == endZ) return true;
            if (!world.TryGetBlock(x, y, z, out var block) || World.Blocks.BlocksMovement(block)) return false;
        }
    }

    private static float Boundary(float origin, float delta, int step)
    {
        if (step == 0) return float.PositiveInfinity;
        var cell = MathF.Floor(origin);
        var next = step > 0 ? cell + 1f - origin : origin - cell;
        return next / MathF.Abs(delta);
    }
}
