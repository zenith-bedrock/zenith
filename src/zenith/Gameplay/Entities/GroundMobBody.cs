using Zenith.Ecs;
using Zenith.World;

namespace Zenith.Gameplay.Entities;

/// <summary>
/// How a walking actor moves through the world: one step if the terrain allows it, falling and landing, and the plain
/// "walk toward a player, sliding around obstacles" chase. Target choice is <see cref="MobTargetSelector"/> (ADR §228); when to chase,
/// how far and how fast is <see cref="MobChase"/>, from the pack (ADR §229). Terrain validity itself stays in <see cref="GroundMobMovement"/>.
/// </summary>
sealed class GroundMobBody(World.World world, EntityRuntime stores)
{
    /// <summary>Moves the actor to (<paramref name="x"/>, <paramref name="z"/>) if the terrain lets it; false (and no change) otherwise.</summary>
    public bool TryMove(EntityId id, float x, float z)
    {
        if (!stores.Positions.TryGet(id, out var pos)) return false;
        if (!GroundMobMovement.TryMoveHorizontal(world, pos.X, pos.Y, pos.Z, x, z, out var resolvedY)) return false;
        ref var p = ref stores.Positions.GetRef(id);
        p.X = x;
        p.Y = resolvedY;
        p.Z = z;
        return true;
    }

    /// <summary>One tick of gravity, falling and landing; <see cref="Velocity.Y"/> is the downward fall speed.</summary>
    public void ApplyGravity(EntityId id)
    {
        if (!stores.Positions.TryGet(id, out var pos)) return;
        ref var vel = ref stores.Velocities.GetRef(id);
        var y = pos.Y;
        if (!GroundMobMovement.ResolveVertical(world, pos.X, pos.Z, ref y, ref vel.Y, out _)) return;
        ref var p = ref stores.Positions.GetRef(id);
        p.Y = y;
    }

    /// <summary>
    /// True when <paramref name="target"/> is in the game, alive and within <paramref name="detectionDistance"/> in 3D (ADR §216: a
    /// player high above or deep below is out of range); also yields the squared distance.
    /// </summary>
    public static bool IsTargetValid(Position pos, Player.Player target, float detectionDistance, out float distanceSquared)
    {
        distanceSquared = DistanceSquared(pos, target);
        return target.IsInGame && !target.IsDead && distanceSquared <= detectionDistance * detectionDistance;
    }

    /// <summary>Feet to feet, in 3D.</summary>
    public static float DistanceSquared(Position pos, Player.Player target)
    {
        var dx = target.PositionX - pos.X;
        var dy = target.PositionY - pos.Y;
        var dz = target.PositionZ - pos.Z;
        return dx * dx + dy * dy + dz * dz;
    }

    /// <summary>Whether a mob whose eyes are <paramref name="eyeHeight"/> above its feet sees the player's eyes (ADR §216).</summary>
    public bool CanSee(Position pos, float eyeHeight, Player.Player target) =>
        LineOfSight.IsClear(world, pos.X, pos.Y + eyeHeight, pos.Z, target.PositionX, target.PositionY + Blocks.PlayerEyeHeight, target.PositionZ);

    /// <summary>
    /// The nearest player in the game, alive, within <paramref name="range"/> in 3D and, when <paramref name="mustSee"/>, in sight: the
    /// choice of the BDS pack's <c>nearest_attackable_target</c> (ADR §216, §228).
    /// </summary>
    public Player.Player? FindNearest(Position pos, float eyeHeight, IReadOnlyList<Player.Player> online, float range, bool mustSee)
    {
        Player.Player? target = null;
        var best = range * range;
        foreach (var player in online)
        {
            if (!player.IsInGame || player.IsDead) continue;
            var distance = DistanceSquared(pos, player);
            if (distance > best || (target is not null && distance >= best)) continue;
            if (mustSee && !CanSee(pos, eyeHeight, player)) continue;
            best = distance;
            target = player;
        }

        return target;
    }

    /// <summary>
    /// One step of <paramref name="step"/> blocks toward <paramref name="target"/> while it is within <paramref name="maxRange"/> in 3D,
    /// stopping when it is <paramref name="stopDistance"/> away horizontally: straight first, then sliding to either side when blocked;
    /// turns the actor toward the way it moved. False when the target is out of range (no step is taken).
    /// </summary>
    public bool ChaseTarget(EntityId id, Player.Player target, float maxRange, float stopDistance, float step)
    {
        if (!stores.Positions.TryGet(id, out var pos)) return false;
        if (!IsTargetValid(pos, target, maxRange, out _)) return false;

        var dx = target.PositionX - pos.X;
        var dz = target.PositionZ - pos.Z;
        var length = MathF.Sqrt(dx * dx + dz * dz);
        if (length <= stopDistance || length <= 0.01f) return true;
        StepAlong(id, pos, dx / length, dz / length, MathF.Min(step, length - stopDistance));
        return true;
    }

    /// <summary>One step of at most <paramref name="step"/> blocks straight away from <paramref name="target"/>, until <paramref name="distance"/> blocks are covered.</summary>
    public void MoveAway(EntityId id, Player.Player target, float distance, float step)
    {
        if (!stores.Positions.TryGet(id, out var pos)) return;
        var dx = pos.X - target.PositionX;
        var dz = pos.Z - target.PositionZ;
        var length = MathF.Sqrt(dx * dx + dz * dz);
        if (length <= 0.01f || distance <= 0f) return;
        StepAlong(id, pos, dx / length, dz / length, MathF.Min(step, distance));
    }

    /// <summary>Turns the actor toward <paramref name="target"/> without moving it.</summary>
    public void Face(EntityId id, Player.Player target)
    {
        if (!stores.Positions.TryGet(id, out var pos)) return;
        var dx = target.PositionX - pos.X;
        var dz = target.PositionZ - pos.Z;
        if (dx * dx + dz * dz <= 0.0001f) return;
        ref var p = ref stores.Positions.GetRef(id);
        p.Yaw = LookMath.MoveYawTowards(p.Yaw, LookMath.YawTowards(dx, dz), LookMath.DefaultMaxTurnDegreesPerTick);
    }

    private void StepAlong(EntityId id, Position pos, float dxn, float dzn, float distance)
    {
        var desiredX = pos.X + dxn * distance;
        var desiredZ = pos.Z + dzn * distance;
        var sideX = -dzn * distance;
        var sideZ = dxn * distance;

        if (TryMove(id, desiredX, desiredZ) ||
            TryMove(id, desiredX + sideX, desiredZ + sideZ) ||
            TryMove(id, desiredX - sideX, desiredZ - sideZ) ||
            TryMove(id, pos.X + sideX, pos.Z + sideZ) ||
            TryMove(id, pos.X - sideX, pos.Z - sideZ))
        {
            ref var p = ref stores.Positions.GetRef(id);
            p.Yaw = LookMath.MoveYawTowards(p.Yaw, LookMath.YawTowards(dxn, dzn), LookMath.DefaultMaxTurnDegreesPerTick);
        }
    }
}
