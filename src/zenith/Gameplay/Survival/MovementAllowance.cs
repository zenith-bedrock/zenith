using System;
using Zenith.Player;
using Zenith.World;

namespace Zenith.Gameplay.Survival;

/// <summary>
/// Opt-in server-side movement speed allowance policy (plan 005 phase I).
/// Off by default; when enabled, logs early strikes first and rubber-bands only once a player sustains
/// <see cref="StrikesBeforeCorrection"/> consecutive over-budget steps.
/// </summary>
readonly record struct MovementAllowancePolicy(
    bool Enabled = false,
    int StrikesBeforeCorrection = 3,
    float ToleranceMultiplier = 1.35f)
{
    public static MovementAllowancePolicy Disabled => new(false, 3, 1.35f);
    public static MovementAllowancePolicy DefaultEnabled => new(true, 3, 1.35f);
}

/// <summary>
/// Pure per-tick horizontal speed allowance computed from the body's <c>minecraft:movement</c> attribute
/// (including Speed/Slowness modifier stacks), sprint/sneak/jump state, surface slipperiness/drag (blue ice,
/// ice/packed ice/frosted ice, soul sand), fluid immersion (water swim/current vs. lava drag), and post-hit
/// knockback grace.
/// </summary>
static class MovementAllowance
{
    /// <summary>Vanilla walking terminal horizontal speed is ~4.317 blocks/s (~0.21585/tick) at attribute 0.10.</summary>
    private const float WalkSpeedPerAttributeUnit = 2.203f;
    private const float SprintMultiplier = 1.30f;
    private const float SneakMultiplier = 0.45f;
    private const float AirborneMomentumBonus = 0.22f;
    private const float SwimSpeedFloor = 0.29f;
    private const float LavaDragMultiplier = 0.55f;
    private const float SoulSandMultiplier = 0.55f;
    private const float IceMultiplier = 2.10f;
    private const float IceSlideBonus = 0.25f;
    private const float BlueIceMultiplier = 2.60f;
    private const float BlueIceSlideBonus = 0.35f;
    private const float DamageKnockbackBonus = 0.90f;
    private const float FloatMargin = 0.03f;
    private const ulong MaxCoalescedTicks = 4UL;

    private enum SurfaceKind
    {
        Normal = 0,
        SoulSand = 1,
        Ice = 2,
        BlueIce = 3,
    }

    public static float MaxHorizontalStep(
        global::Zenith.Player.Player player,
        in MovementInputState input,
        ulong previousInputTick,
        ulong currentTick,
        float toleranceMultiplier = 1.35f)
    {
        var world = player.Level;
        var fromX = player.PositionX;
        var fromY = player.PositionY;
        var fromZ = player.PositionZ;
        var wasOnGround = player.IsOnGround;

        var movementAttr = MathF.Max(0.01f, player.Body.Attributes.Value(Attr.Movement));
        var attrRatio = MathF.Max(1f, movementAttr / 0.10f);
        var sprinting = (player.IsSprinting || input.SprintStart) && !input.Sneaking;
        var groundedBothEnds = wasOnGround && input.OnGround;

        var perTick = movementAttr * WalkSpeedPerAttributeUnit;
        if (sprinting)
            perTick *= SprintMultiplier;
        else if (input.Sneaking && groundedBothEnds)
            perTick *= SneakMultiplier;

        if (!groundedBothEnds)
            perTick += AirborneMomentumBonus * attrRatio;

        var originSurface = ProbeSurface(world, fromX, fromY, fromZ);
        var destSurface = ProbeSurface(world, input.X, input.Y, input.Z);
        if (originSurface == SurfaceKind.BlueIce || destSurface == SurfaceKind.BlueIce)
        {
            perTick = perTick * BlueIceMultiplier + BlueIceSlideBonus;
        }
        else if (originSurface == SurfaceKind.Ice || destSurface == SurfaceKind.Ice)
        {
            perTick = perTick * IceMultiplier + IceSlideBonus;
        }
        else if (groundedBothEnds && originSurface == SurfaceKind.SoulSand && destSurface == SurfaceKind.SoulSand)
        {
            perTick *= SoulSandMultiplier;
        }

        var originFluid = ProbeFluid(world, fromX, fromY, fromZ);
        var destFluid = ProbeFluid(world, input.X, input.Y, input.Z);
        if (originFluid == FluidType.Water || destFluid == FluidType.Water || player.IsSwimming)
        {
            perTick = MathF.Max(perTick, SwimSpeedFloor * attrRatio);
        }
        else if (originFluid == FluidType.Lava && destFluid == FluidType.Lava && groundedBothEnds)
        {
            perTick *= LavaDragMultiplier;
        }

        if (player.Body.Health.IsInDamageWindow(currentTick))
            perTick += DamageKnockbackBonus;

        var elapsedTicks = previousInputTick > 0 && input.InputTick > previousInputTick
            ? Math.Clamp(input.InputTick - previousInputTick, 1UL, MaxCoalescedTicks)
            : 1UL;

        var tolerance = MathF.Max(1f, toleranceMultiplier);
        return perTick * elapsedTicks * tolerance + FloatMargin;
    }

    private static SurfaceKind ProbeSurface(World.World world, float x, float y, float z)
    {
        var bx = (int)MathF.Floor(x);
        var bz = (int)MathF.Floor(z);

        var best = ClassifySurfaceBlock(world, bx, (int)MathF.Floor(y), bz);
        best = MergeSurface(best, ClassifySurfaceBlock(world, bx, (int)MathF.Floor(y - 0.2f), bz));

        var deeper = ClassifySurfaceBlock(world, bx, (int)MathF.Floor(y - 0.6f), bz);
        if (deeper >= SurfaceKind.Ice)
            best = MergeSurface(best, deeper);

        return best;
    }

    private static SurfaceKind MergeSurface(SurfaceKind a, SurfaceKind b) =>
        (SurfaceKind)Math.Max((int)a, (int)b);

    private static SurfaceKind ClassifySurfaceBlock(World.World world, int x, int y, int z)
    {
        if (!world.TryGetBlock(x, y, z, out var id) || !Blocks.TryGetName(id, out var name))
            return SurfaceKind.Normal;

        return name switch
        {
            "minecraft:blue_ice" => SurfaceKind.BlueIce,
            "minecraft:ice" or "minecraft:packed_ice" or "minecraft:frosted_ice" => SurfaceKind.Ice,
            "minecraft:soul_sand" => SurfaceKind.SoulSand,
            _ => SurfaceKind.Normal,
        };
    }

    private static FluidType ProbeFluid(World.World world, float x, float y, float z)
    {
        var bx = (int)MathF.Floor(x);
        var bz = (int)MathF.Floor(z);
        var feetFluid = world.TryGetBlock(bx, (int)MathF.Floor(y + 0.1f), bz, out var feetId)
            ? Blocks.FluidOf(feetId)
            : FluidType.None;
        if (feetFluid == FluidType.Water)
            return FluidType.Water;

        var headFluid = world.TryGetBlock(bx, (int)MathF.Floor(y + Blocks.PlayerEyeHeight), bz, out var headId)
            ? Blocks.FluidOf(headId)
            : FluidType.None;
        if (headFluid == FluidType.Water)
            return FluidType.Water;

        return feetFluid != FluidType.None ? feetFluid : headFluid;
    }
}
