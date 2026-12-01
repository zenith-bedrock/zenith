using Zenith.Ecs;
using Zenith.World;

namespace Zenith.Gameplay.Entities;

/// <summary>
/// How a minecart moves (ADR §405), as Falcon's <c>MinecartActor::tickMovement</c> reads BDS: gravity, then along the rail under it when
/// there is one (its speed laid along the rail, slopes pushing and lifting it, curves turning it, golden rails braking or boosting it), or
/// clamped and dragged off a rail. Pure physics over the world, a position and a velocity; <see cref="MinecartSystem"/> decides when.
/// </summary>
static class MinecartRails
{
    public const float Width = 0.98f;
    public const float Height = 0.7f;

    public const float Gravity = 0.08f;
    public const float MaxSpeed = 0.4f;
    public const float MaxRailSpeed = 2f;
    public const float SlopePush = 0.0078125f;
    public const float BrakeStopSquared = 0.0009f;
    public const float Brake = 0.5f;
    public const float RiddenSpeed = 0.75f;
    public const float RiderPush = 0.1f;
    public const float RiderPushSpeedSquared = 0.01f;
    public const float HeightToSpeed = 0.05f;
    public const float BoostMinSpeed = 0.01f;
    public const float Boost = 0.06f;
    public const float StartPush = 0.02f;
    public const float SnapLift = 0.00001f;
    public const float RiddenSlowdown = 0.997f;
    public const float EmptySlowdown = 0.96f;
    public const float OffRailGround = 0.5f;
    public const float OffRailAir = 0.95f;
    private const float TurnMinSpeedSquared = 0.0001f;

    /// <summary>By <c>rail_direction</c>, the two neighbours a rail joins (Falcon's <c>EXITS</c>).</summary>
    private static readonly (int X, int Y, int Z)[][] Exits =
    [
        [(0, 0, -1), (0, 0, 1)],
        [(-1, 0, 0), (1, 0, 0)],
        [(-1, -1, 0), (1, 0, 0)],
        [(-1, 0, 0), (1, -1, 0)],
        [(0, 0, -1), (0, -1, 1)],
        [(0, -1, -1), (0, 0, 1)],
        [(0, 0, 1), (1, 0, 0)],
        [(0, 0, 1), (-1, 0, 0)],
        [(0, 0, -1), (-1, 0, 0)],
        [(0, 0, -1), (1, 0, 0)],
    ];

    /// <summary>What drives the minecart this tick besides the world: whether it carries a rider, and the rider's forward input and look.</summary>
    public readonly record struct Drive(bool Ridden, float RiderForward = 0f, float RiderYaw = 0f, bool Powered = false);

    /// <summary>One tick of movement. <paramref name="onGround"/> is carried between ticks, as the actor's on-ground flag.</summary>
    public static void Step(World.World world, ref Position position, ref Velocity velocity, ref bool onGround, in Drive drive)
    {
        velocity.Y -= Gravity;
        var rail = RailUnder(world, position.X, position.Y, position.Z);
        if (RailShape.IsRail(world.GetBlock(rail.X, rail.Y, rail.Z)))
        {
            MoveAlongRail(world, rail, ref position, ref velocity, ref onGround, drive);
            onGround = true;
        }
        else
            MoveOffRail(world, ref position, ref velocity, ref onGround);

        Face(ref position, velocity);
    }

    /// <summary>The rail cell under a position: its own cell, or the one below when only that is a rail (Falcon's <c>railUnder</c>).</summary>
    public static (int X, int Y, int Z) RailUnder(World.World world, float x, float y, float z)
    {
        var (bx, by, bz) = ((int)MathF.Floor(x), (int)MathF.Floor(y), (int)MathF.Floor(z));
        if (!RailShape.IsRail(world.GetBlock(bx, by, bz)) && RailShape.IsRail(world.GetBlock(bx, by - 1, bz))) by--;
        return (bx, by, bz);
    }

    /// <summary>The point on the rail under a position, at the rail's height there (Falcon's <c>railPosition</c>); null off a rail.</summary>
    public static (float X, float Y, float Z)? RailPosition(World.World world, float x, float y, float z)
    {
        var rail = RailUnder(world, x, y, z);
        var id = world.GetBlock(rail.X, rail.Y, rail.Z);
        if (!RailShape.IsRail(id)) return null;

        var exits = Exits[RailShape.DirectionOf(id)];
        var fromX = rail.X + 0.5f + exits[0].X * 0.5f;
        var fromY = rail.Y + exits[0].Y * 0.5f;
        var fromZ = rail.Z + 0.5f + exits[0].Z * 0.5f;
        var alongX = rail.X + 0.5f + exits[1].X * 0.5f - fromX;
        var alongY = (rail.Y + exits[1].Y * 0.5f - fromY) * 2f;
        var alongZ = rail.Z + 0.5f + exits[1].Z * 0.5f - fromZ;
        var t = Along(x, z, rail, fromX, fromZ, alongX, alongZ);
        var resultY = fromY + alongY * t;
        if (alongY < 0f) resultY += 1f;
        else if (alongY > 0f) resultY += 0.5f;
        return (fromX + alongX * t, resultY, fromZ + alongZ * t);
    }

    private static float Along(float x, float z, (int X, int Y, int Z) rail, float fromX, float fromZ, float alongX, float alongZ) =>
        alongX == 0f ? z - rail.Z
        : alongZ == 0f ? x - rail.X
        : ((x - fromX) * alongX + (z - fromZ) * alongZ) * 2f;

    private static void MoveAlongRail(World.World world, (int X, int Y, int Z) rail, ref Position position, ref Velocity velocity, ref bool onGround,
        in Drive drive)
    {
        var start = (position.X, position.Y, position.Z);
        var before = RailPosition(world, start.X, start.Y, start.Z);
        var railId = world.GetBlock(rail.X, rail.Y, rail.Z);
        var direction = RailShape.DirectionOf(railId);
        var exits = Exits[direction];
        var golden = Blocks.Catalog.States.FamilyOf(railId)?.Name == "minecraft:golden_rail";
        var powered = golden && (drive.Powered || Blocks.Catalog.States.Bit(railId, StateKeys.RailData));
        var brake = golden && !powered;

        var (mx, my, mz) = (velocity.X, velocity.Y, velocity.Z);
        switch (direction)
        {
            case RailShape.AscendingEast: mx -= SlopePush; break;
            case RailShape.AscendingWest: mx += SlopePush; break;
            case RailShape.AscendingNorth: mz += SlopePush; break;
            case RailShape.AscendingSouth: mz -= SlopePush; break;
        }

        // The speed follows the rail, in the direction the minecart already goes.
        float railX = exits[1].X - exits[0].X, railZ = exits[1].Z - exits[0].Z;
        if (mx * railX + mz * railZ < 0f) (railX, railZ) = (-railX, -railZ);
        var speed = MathF.Min(MaxRailSpeed, MathF.Sqrt(mx * mx + mz * mz));
        var railLength = MathF.Sqrt(railX * railX + railZ * railZ);
        mx = railX * speed / railLength;
        mz = railZ * speed / railLength;

        // A rider walking forward nudges a minecart that has nearly stopped.
        if (drive.Ridden && drive.RiderForward > 0f && mx * mx + mz * mz < RiderPushSpeedSquared)
        {
            var yaw = drive.RiderYaw * (MathF.PI / 180f);
            mx -= MathF.Sin(yaw) * RiderPush;
            mz += MathF.Cos(yaw) * RiderPush;
            brake = false;
        }

        if (brake)
        {
            if (mx * mx + mz * mz < BrakeStopSquared) (mx, my, mz) = (0f, 0f, 0f);
            else (mx, my, mz) = (mx * Brake, 0f, mz * Brake);
        }

        if (drive.Ridden) (mx, mz) = (mx * RiddenSpeed, mz * RiddenSpeed);
        var maxSpeed = world.FluidAt((int)MathF.Floor(start.X), (int)MathF.Floor(start.Y), (int)MathF.Floor(start.Z)) == FluidType.Water
            ? MaxSpeed * 0.5f
            : MaxSpeed;
        mx = Math.Clamp(mx, -maxSpeed, maxSpeed);
        mz = Math.Clamp(mz, -maxSpeed, maxSpeed);
        velocity = new Velocity { X = mx, Y = my, Z = mz };

        // Snapped onto the rail: the point of its segment closest to where the minecart stands.
        var fromX = rail.X + 0.5f + exits[0].X * 0.5f;
        var fromZ = rail.Z + 0.5f + exits[0].Z * 0.5f;
        var alongX = rail.X + 0.5f + exits[1].X * 0.5f - fromX;
        var alongZ = rail.Z + 0.5f + exits[1].Z * 0.5f - fromZ;
        var t = Along(start.X, start.Z, rail, fromX, fromZ, alongX, alongZ);
        position.X = fromX + alongX * t;
        position.Y = rail.Y + (RailShape.IsAscending(direction) ? 1f : 0f) + SnapLift;
        position.Z = fromZ + alongZ * t;

        Move(world, ref position, ref velocity, ref onGround, mx, 0f, mz);

        // A slope lifts the minecart a block when it reaches its upper end.
        var (blockX, blockZ) = ((int)MathF.Floor(position.X), (int)MathF.Floor(position.Z));
        if (direction is RailShape.AscendingSouth or RailShape.AscendingEast && blockX - rail.X == exits[0].X && blockZ - rail.Z == exits[0].Z)
            position.Y += exits[0].Y;
        else if (direction is RailShape.AscendingWest or RailShape.AscendingNorth && blockX - rail.X == exits[1].X && blockZ - rail.Z == exits[1].Z)
            position.Y += exits[1].Y;

        // Going down gains speed, going up loses it.
        var after = RailPosition(world, position.X, position.Y, position.Z);
        if (before is { } b && after is { } a)
        {
            var horizontal = MathF.Sqrt(velocity.X * velocity.X + velocity.Z * velocity.Z);
            if (horizontal > 0f)
            {
                var faster = (b.Y - a.Y) * HeightToSpeed + horizontal;
                velocity.X = velocity.X / horizontal * faster;
                velocity.Z = velocity.Z / horizontal * faster;
            }
            position.Y = a.Y;
        }

        // Leaving the rail's block turns the speed toward the block entered.
        var enteredX = (int)MathF.Floor(position.X) - rail.X;
        var enteredZ = (int)MathF.Floor(position.Z) - rail.Z;
        if (enteredX != 0 || enteredZ != 0)
        {
            var horizontal = MathF.Sqrt(velocity.X * velocity.X + velocity.Z * velocity.Z);
            velocity.X = enteredX * horizontal;
            velocity.Z = enteredZ * horizontal;
        }

        // applyNaturalSlowdown: a ridden minecart barely slows; the vertical speed stops.
        var factor = drive.Ridden ? RiddenSlowdown : EmptySlowdown;
        velocity = new Velocity { X = velocity.X * factor, Y = 0f, Z = velocity.Z * factor };

        if (!powered || brake) return;
        var speedNow = MathF.Sqrt(velocity.X * velocity.X + velocity.Z * velocity.Z);
        if (speedNow > BoostMinSpeed)
        {
            velocity.X += velocity.X / speedNow * Boost;
            velocity.Z += velocity.Z / speedNow * Boost;
        }
        else if (direction == RailShape.EastWest)
        {
            // A stopped minecart starts away from a solid block beside the rail.
            if (IsSolidBeside(world, rail.X - 1, rail.Y, rail.Z)) velocity.X = StartPush;
            else if (IsSolidBeside(world, rail.X + 1, rail.Y, rail.Z)) velocity.X = -StartPush;
        }
        else if (direction == RailShape.NorthSouth)
        {
            if (IsSolidBeside(world, rail.X, rail.Y, rail.Z - 1)) velocity.Z = StartPush;
            else if (IsSolidBeside(world, rail.X, rail.Y, rail.Z + 1)) velocity.Z = -StartPush;
        }
    }

    private static bool IsSolidBeside(World.World world, int x, int y, int z)
    {
        var id = world.GetBlock(x, y, z);
        return Blocks.BlocksMovement(id) && !RailShape.IsRail(id);
    }

    /// <summary>Off a rail the minecart keeps its top speed, drags on the ground and a little in the air (Falcon's <c>_moveOffRail</c>).</summary>
    private static void MoveOffRail(World.World world, ref Position position, ref Velocity velocity, ref bool onGround)
    {
        velocity.X = Math.Clamp(velocity.X, -MaxSpeed, MaxSpeed);
        velocity.Z = Math.Clamp(velocity.Z, -MaxSpeed, MaxSpeed);
        if (onGround)
        {
            velocity.X *= OffRailGround;
            velocity.Y *= OffRailGround;
            velocity.Z *= OffRailGround;
        }

        Move(world, ref position, ref velocity, ref onGround, velocity.X, velocity.Y, velocity.Z);
        if (onGround) return;
        velocity.X *= OffRailAir;
        velocity.Y *= OffRailAir;
        velocity.Z *= OffRailAir;
    }

    /// <summary>
    /// Moves the minecart's box by the motion, one axis at a time (Y, then X, then Z), stopping an axis where a solid cell would overlap it;
    /// a stopped axis loses its speed. Rails do not stop it. It does not step up.
    /// </summary>
    private static void Move(World.World world, ref Position position, ref Velocity velocity, ref bool onGround, float dx, float dy, float dz)
    {
        if (dy != 0f)
        {
            if (Fits(world, position.X, position.Y + dy, position.Z)) position.Y += dy;
            else
            {
                // Falling onto a block: it comes to rest on the block's top.
                var top = MathF.Floor(position.Y + dy) + 1f;
                if (dy < 0f && top <= position.Y && Fits(world, position.X, top, position.Z)) position.Y = top;
                velocity.Y = 0f;
            }
        }
        onGround = !Fits(world, position.X, position.Y - 0.01f, position.Z);

        if (dx != 0f)
        {
            if (Fits(world, position.X + dx, position.Y, position.Z)) position.X += dx;
            else velocity.X = 0f;
        }
        if (dz != 0f)
        {
            if (Fits(world, position.X, position.Y, position.Z + dz)) position.Z += dz;
            else velocity.Z = 0f;
        }
    }

    private static bool Fits(World.World world, float x, float y, float z)
    {
        const float half = Width / 2f;
        var (minX, maxX) = ((int)MathF.Floor(x - half), (int)MathF.Floor(x + half - 1e-4f));
        var (minY, maxY) = ((int)MathF.Floor(y), (int)MathF.Floor(y + Height - 1e-4f));
        var (minZ, maxZ) = ((int)MathF.Floor(z - half), (int)MathF.Floor(z + half - 1e-4f));
        for (var bx = minX; bx <= maxX; bx++)
        for (var by = minY; by <= maxY; by++)
        for (var bz = minZ; bz <= maxZ; bz++)
        {
            var id = world.GetBlock(bx, by, bz);
            if (Blocks.BlocksMovement(id) && !RailShape.IsRail(id)) return false;
        }
        return true;
    }

    /// <summary>The minecart turns the way it moves; a reversal keeps its line instead of spinning round (Falcon's <c>_faceMotion</c>).</summary>
    private static void Face(ref Position position, in Velocity velocity)
    {
        if (velocity.X * velocity.X + velocity.Z * velocity.Z < TurnMinSpeedSquared) return;
        var yaw = MathF.Atan2(velocity.Z, velocity.X) * (180f / MathF.PI);
        if (MathF.Abs(MathF.IEEERemainder(yaw - position.Yaw, 360f)) > 170f) yaw += 180f;
        position.Yaw = (float)Math.IEEERemainder(yaw, 360f);
    }
}
