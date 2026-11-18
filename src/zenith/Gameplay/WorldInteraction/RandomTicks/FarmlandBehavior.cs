using Zenith.Gameplay.Policy;
using Zenith.World;

namespace Zenith.Gameplay.WorldInteraction.RandomTicks;

/// <summary>
/// Farmland hydration and dry decay (plan 005 phase F). Water within 4 blocks horizontally at the same height or one above,
/// or positional rain on the space above (<see cref="WorldEnvironment.IsRainingAt"/>), saturates moisture to 7. Without
/// either, moisture falls one step per random tick and dry farmland with no crop standing on it reverts to dirt.
/// </summary>
sealed class FarmlandBehavior : IRandomTickBehavior
{
    public const int WaterReach = 4;
    public const int MaxMoisture = 7;

    public void OnRandomTick(RandomTickContext tick)
    {
        var states = Blocks.Catalog.States;
        var moisture = states.Int(tick.BlockRuntimeId, StateKeys.MoisturizedAmount);
        var wet = tick.World.Environment.IsRainingAt(tick.X, tick.Y + 1, tick.Z) || HasWaterNearby(tick, tick.X, tick.Y, tick.Z);

        if (wet)
        {
            if (moisture >= MaxMoisture) return;
            var saturated = tick.BlockRuntimeId;
            if (states.TrySet(ref saturated, StateKeys.MoisturizedAmount, MaxMoisture))
                _ = tick.TrySet(EnvironmentCause.Spread, tick.X, tick.Y, tick.Z, saturated);
            return;
        }

        if (moisture > 0)
        {
            var drier = tick.BlockRuntimeId;
            if (states.TrySet(ref drier, StateKeys.MoisturizedAmount, moisture - 1))
                _ = tick.TrySet(EnvironmentCause.Decay, tick.X, tick.Y, tick.Z, drier);
            return;
        }

        if (tick.TryGetBlock(tick.X, tick.Y + 1, tick.Z, out var above) && Blocks.IsCrop(above))
            return;

        _ = tick.TrySet(EnvironmentCause.Decay, tick.X, tick.Y, tick.Z, Blocks.Dirt);
    }

    public static bool HasWaterNearby(RandomTickContext tick, int cx, int cy, int cz)
    {
        for (var dy = 0; dy <= 1; dy++)
            for (var dx = -WaterReach; dx <= WaterReach; dx++)
                for (var dz = -WaterReach; dz <= WaterReach; dz++)
                    if (tick.TryGetBlock(cx + dx, cy + dy, cz + dz, out var block) && Blocks.FluidOf(block) == FluidType.Water)
                        return true;
        return false;
    }
}
