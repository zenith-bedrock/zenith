using Zenith.World;

namespace Zenith.Gameplay.Entities;

/// <summary>
/// Phase XXIX rewrite: replaces the old "non-air == support" probe (any non-air block, including
/// water, counted as solid ground — a ground mob standing over a lake read as standing on land) with
/// real physical semantics (<see cref="Blocks.CanSupportGroundActor"/>) plus a small deterministic
/// vertical model (gravity, falling, landing, one-block step-up). Still a pure resolution predicate
/// over primitives — it does not know what a "mob" is, does not choose a heading, and never touches
/// replication. Every ground species (Position + Velocity.Y reused as a fall-speed magnitude) calls the same two static
/// methods. See
/// docs/history/phases/phase-xxix-ground-actor-physics-findings.md for the research behind the
/// constants and the behavioral decisions this makes.
/// </summary>
static class GroundMobMovement
{
    /// <summary>
    /// Per-tick downward acceleration, blocks/tick². Vanilla living-entity gravity — corroborated
    /// independently by PocketMine-MP (<c>Living::getInitialGravity</c>) and Basalt
    /// (<c>EntityMovementTrait.GravityPerTick</c>). Deliberately distinct from
    /// <see cref="WorldInteraction.GravitySystem"/>'s falling-block gravity (0.04) — sand/gravel and
    /// living entities have genuinely different fall rates in vanilla, not an inconsistency to unify.
    /// </summary>
    public const float Gravity = 0.08f;

    /// <summary>Per-tick fall-speed retention factor (drag = 0.02) — same sources as <see cref="Gravity"/>.</summary>
    public const float Drag = 0.98f;

    /// <summary>Blocks per tick a ground mob rises while submerged (about the pace of a swimmer treading water).</summary>
    public const float FloatSpeed = 0.04f;

    /// <summary>Magnitude cap on downward fall speed, blocks/tick — same sources as <see cref="Gravity"/>.</summary>
    public const float TerminalFallSpeed = 3.92f;

    /// <summary>
    /// AI's chosen horizontal destination, resolved against real physical occupancy. Deliberately
    /// carries no support requirement — Phase XXIX explicitly allows a mob to walk off a ledge or
    /// down a slope; whether it then falls is <see cref="ResolveVertical"/>'s job on the next tick,
    /// not this one's gate. Tries the destination at the current Y first (flat ground, descending
    /// terrain), then one block higher (one-block step-up, general two-cell retry — not a special
    /// case limited to "exactly one block tall") before failing. <paramref name="resolvedY"/> equals
    /// <paramref name="y"/> unless a step-up was taken.
    /// </summary>
    public static bool TryMoveHorizontal(
        World.World world, float x, float y, float z, float desiredX, float desiredZ, out float resolvedY, int bodyCells = DefaultBodyCells)
    {
        var feetY = (int)MathF.Floor(y);
        if (IsClear(world, desiredX, feetY, desiredZ, bodyCells))
        {
            resolvedY = y;
            return true;
        }

        var steppedFeetY = feetY + 1;
        if (IsClear(world, desiredX, steppedFeetY, desiredZ, bodyCells) && IsClear(world, x, steppedFeetY, z, bodyCells))
        {
            resolvedY = steppedFeetY;
            return true;
        }

        resolvedY = y;
        return false;
    }

    /// <summary>The cells a body occupies when its height is not given: feet and head, two.</summary>
    public const int DefaultBodyCells = 2;

    /// <summary>How many cells tall a body of <paramref name="height"/> blocks is: its collision box rounded up, at least one (ADR §231).</summary>
    public static int BodyCellsFor(float height) => Math.Max(1, (int)MathF.Ceiling(height - 0.001f));

    /// <summary>
    /// Falcon's <c>MoveControl</c> (ADR §229): each tick a walking mob whose horizontal motion is at most
    /// √<see cref="SaturatedSpeedRatio"/> of its speed adds <see cref="WalkAcceleration"/> × speed toward where it is going.
    /// </summary>
    public const float WalkAcceleration = 0.33f;

    /// <inheritdoc cref="WalkAcceleration"/>
    public const float SaturatedSpeedRatio = 0.4756f;

    /// <summary>
    /// Falcon's <c>PreMoveTravelVelocitySystem</c> before the move, for a mob with no friction components standing on a block of the
    /// default friction 0.6: the ground keeps 0.6^0.5574929506502402 of the motion, and the air 0.95 of what is left (ADR §229).
    /// </summary>
    public static readonly float GroundMotionKept = MathF.Pow(0.6f, 0.5574929506502402f) * 0.95f;

    /// <summary>
    /// Blocks a tick a mob walking at <paramref name="speed"/> (<c>minecraft:movement</c> × its goal's <c>speed_multiplier</c>) covers on
    /// level ground of the default friction, as Falcon's controls move it (ADR §229). From rest, the motion follows
    /// <c>m' = (m + 0.33·s)·k</c> while <c>m² ≤ 0.4756·s²</c>, else <c>m' = m·k</c>, with k = <see cref="GroundMotionKept"/>; it settles
    /// into a four-tick cycle whose mean is 0.6196 × speed. Zenith moves a mob kinematically, so it walks that mean every tick.
    /// </summary>
    public static float WalkStepPerTick(float speed) => speed * WalkStepPerSpeed;

    /// <summary>The mean of <see cref="WalkStepPerTick"/>'s cycle for a speed of 1 (about 0.6196).</summary>
    public static readonly float WalkStepPerSpeed = SettledWalkStep();

    private static float SettledWalkStep()
    {
        // The cycle repeats every four ticks from about the twentieth; 400 warm-up ticks, then the mean of 400 (whole cycles).
        float motion = 0f, sum = 0f;
        for (var tick = 0; tick < 800; tick++)
        {
            if (motion * motion <= SaturatedSpeedRatio) motion += WalkAcceleration;
            motion *= GroundMotionKept;
            if (tick >= 400) sum += motion;
        }
        return sum / 400f;
    }

    /// <summary>Maximum downward sink rate while inside powder snow, blocks/tick.</summary>
    public const float PowderSnowSinkSpeed = 0.08f;

    /// <summary>
    /// One tick of gravity: applies while unsupported, halts and lands the instant the fall crosses a
    /// supporting block's top face — gradual acceleration with a per-tick landing check, matching
    /// every reference implementation consulted (none snap-teleport a fall). Returns whether
    /// <paramref name="y"/> changed. <paramref name="fallSpeed"/> is caller-owned state (ECS:
    /// <c>Velocity.Y</c> reused as a downward-speed magnitude, matching <see cref="WorldInteraction.GravitySystem"/>'s
    /// own <c>FallingBlockEntry.VelocityY</c> convention) — this method
    /// only ever reads/writes it and <paramref name="y"/>, never decides whether it should be called.
    /// </summary>
    public static bool ResolveVertical(World.World world, float x, float z, ref float y, ref float fallSpeed, out bool grounded)
    {
        var blockX = (int)MathF.Floor(x);
        var blockZ = (int)MathF.Floor(z);
        var feetY = (int)MathF.Floor(y);
        var currentBlock = world.GetBlock(blockX, feetY, blockZ);

        // In a liquid a ground mob does not fall: it floats up until it breaks the surface, then stays there.
        if (Blocks.IsFluid(currentBlock))
        {
            fallSpeed = 0f;
            grounded = true;
            if (!Blocks.IsFluid(world.GetBlock(blockX, feetY + 1, blockZ))) return false;
            y += FloatSpeed;
            return true;
        }

        if (fallSpeed <= 0f && Blocks.CanSupportGroundActor(world.GetBlock(blockX, feetY - 1, blockZ)))
        {
            fallSpeed = 0f;
            grounded = true;
            return false;
        }

        fallSpeed += Gravity;
        fallSpeed *= Drag;
        var cap = Blocks.IsPowderSnow(currentBlock) ? PowderSnowSinkSpeed : TerminalFallSpeed;
        if (fallSpeed > cap) fallSpeed = cap;

        var candidateY = y - fallSpeed;
        var candidateFeetY = (int)MathF.Floor(candidateY);

        for (var checkY = feetY - 1; checkY >= candidateFeetY; checkY--)
        {
            if (!Blocks.CanSupportGroundActor(world.GetBlock(blockX, checkY, blockZ))) continue;
            y = checkY + 1;
            fallSpeed = 0f;
            grounded = true;
            return true;
        }

        y = candidateY;
        grounded = false;
        return true;
    }

    /// <summary>
    /// Narrow support-and-occupancy check for movers that carry no vertical model of their own —
    /// Minecart's velocity-rolling fallback and Enderman's teleport-landing validation, neither of
    /// which walk tick-by-tick or fall. Same shape as the pre-Phase-XXIX check (literal air occupancy,
    /// real solid support underneath), with only the water-as-support bug fixed. Movers with genuine
    /// continuous walking use <see cref="TryMoveHorizontal"/>/<see cref="ResolveVertical"/> instead.
    /// </summary>
    public static bool IsSupportedGroundCell(World.World world, float x, float y, float z)
    {
        var blockX = (int)MathF.Floor(x);
        var blockY = (int)MathF.Floor(y);
        var blockZ = (int)MathF.Floor(z);
        return Blocks.IsAir(world.GetBlock(blockX, blockY, blockZ)) &&
               Blocks.IsAir(world.GetBlock(blockX, blockY + 1, blockZ)) &&
               Blocks.CanSupportGroundActor(world.GetBlock(blockX, blockY - 1, blockZ));
    }

    private static bool IsClear(World.World world, float x, int y, float z, int cells)
    {
        var blockX = (int)MathF.Floor(x);
        var blockZ = (int)MathF.Floor(z);
        for (var cell = y; cell < y + cells; cell++)
            if (!Blocks.CanOccupy(world.GetBlock(blockX, cell, blockZ))) return false;
        return true;
    }
}
