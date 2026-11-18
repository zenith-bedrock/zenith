using Zenith.Gameplay.Policy;
using Zenith.World;

namespace Zenith.Gameplay.WorldInteraction.RandomTicks;

/// <summary>
/// Crop growth (plan 005 phase F), following vanilla's moisture and row-planting growth-points formula. Requires brightness
/// at least <see cref="MinBrightness"/> at or above the crop; advances <c>growth</c> by 1 up to 7.
/// </summary>
sealed class CropGrowthBehavior : IRandomTickBehavior
{
    public const int MinBrightness = 9;
    public const int MaxGrowth = 7;

    public void OnRandomTick(RandomTickContext tick)
    {
        var states = Blocks.Catalog.States;
        var growth = states.Int(tick.BlockRuntimeId, StateKeys.CropGrowth);
        if (growth >= MaxGrowth) return;

        var light = Math.Max(tick.BrightnessAt(tick.X, tick.Y, tick.Z), tick.BrightnessAt(tick.X, tick.Y + 1, tick.Z));
        if (light < MinBrightness) return;

        var points = GrowthPoints(tick, tick.X, tick.Y, tick.Z, states.FamilyOf(tick.BlockRuntimeId));
        var odds = (int)(25f / points) + 1;
        if (tick.Random.Next(odds) != 0) return;

        var next = tick.BlockRuntimeId;
        if (states.TrySet(ref next, StateKeys.CropGrowth, growth + 1))
            _ = tick.TrySet(EnvironmentCause.Growth, tick.X, tick.Y, tick.Z, next);
    }

    public static float GrowthPoints(RandomTickContext tick, int x, int y, int z, BlockFamily? cropFamily)
    {
        var states = Blocks.Catalog.States;
        var points = 1f;
        for (var dx = -1; dx <= 1; dx++)
            for (var dz = -1; dz <= 1; dz++)
            {
                if (!tick.TryGetBlock(x + dx, y - 1, z + dz, out var soil) || !Blocks.IsFarmland(soil))
                    continue;
                var bonus = states.Int(soil, StateKeys.MoisturizedAmount) > 0 ? 3f : 1f;
                if (dx != 0 || dz != 0) bonus *= 0.25f;
                points += bonus;
            }

        if (cropFamily is null) return points;

        var north = SameCrop(tick, x, y, z - 1, cropFamily);
        var south = SameCrop(tick, x, y, z + 1, cropFamily);
        var west = SameCrop(tick, x - 1, y, z, cropFamily);
        var east = SameCrop(tick, x + 1, y, z, cropFamily);
        var diagonal =
            SameCrop(tick, x - 1, y, z - 1, cropFamily) ||
            SameCrop(tick, x + 1, y, z - 1, cropFamily) ||
            SameCrop(tick, x - 1, y, z + 1, cropFamily) ||
            SameCrop(tick, x + 1, y, z + 1, cropFamily);

        if (diagonal || ((west || east) && (north || south)))
            points *= 0.5f;

        return points;
    }

    private static bool SameCrop(RandomTickContext tick, int x, int y, int z, BlockFamily cropFamily) =>
        tick.TryGetBlock(x, y, z, out var block) && Blocks.Catalog.States.FamilyOf(block) == cropFamily;
}
