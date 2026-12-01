using Zenith.Gameplay.Policy;
using Zenith.World;

namespace Zenith.Gameplay.WorldInteraction.RandomTicks;

/// <summary>
/// Ice melts when block light at the cell exceeds <see cref="MeltBlockLightThreshold"/> (vanilla: &gt; 11): into water when
/// something below holds it, or into air when suspended over open air.
/// </summary>
sealed class IceMeltBehavior : IRandomTickBehavior
{
    public const int MeltBlockLightThreshold = 11;

    public void OnRandomTick(RandomTickContext tick)
    {
        if (tick.World.Environment.BlockLight(tick.X, tick.Y, tick.Z) <= MeltBlockLightThreshold) return;
        var hasFloor = tick.TryGetBlock(tick.X, tick.Y - 1, tick.Z, out var below) && !Blocks.IsAir(below);
        _ = tick.TrySet(EnvironmentCause.Decay, tick.X, tick.Y, tick.Z, hasFloor ? Blocks.Water : Blocks.Air);
    }
}

/// <summary>Snow layers melt into air when block light at the cell exceeds <see cref="IceMeltBehavior.MeltBlockLightThreshold"/>.</summary>
sealed class SnowMeltBehavior : IRandomTickBehavior
{
    public void OnRandomTick(RandomTickContext tick)
    {
        if (tick.World.Environment.BlockLight(tick.X, tick.Y, tick.Z) <= IceMeltBehavior.MeltBlockLightThreshold) return;
        _ = tick.TrySet(EnvironmentCause.Decay, tick.X, tick.Y, tick.Z, Blocks.Air);
    }
}

/// <summary>
/// Per-column surface climate pass (plan 005 phases E/F): freezes sky-exposed source water next to a shore when the cell's
/// altitude-adjusted temperature is at or below freezing and block light is below 10, and accumulates snow layers while it is
/// snowing up to the biome's <c>snowAccumulation</c> ceiling. Keeping this on the column surface rather than marking every
/// water cell <c>RandomTick</c> preserves the zero-cost ocean column invariant.
/// </summary>
static class ClimateSurfacePass
{
    public const int FreezeMaxBlockLight = 9;

    public static void SampleColumn(WorldColumn column, RandomTickContext context, int attempts)
    {
        var world = context.World;
        var originX = ChunkMath.ChunkOrigin(column.Coord.X);
        var originZ = ChunkMath.ChunkOrigin(column.Coord.Z);

        // Temperature only drops with altitude, so MaxY is the coldest cell in the column. Warm columns exit in one check.
        if (!world.Environment.FreezesAt(originX + 8, world.Height.MaxY, originZ + 8)) return;

        for (var i = 0; i < attempts; i++)
        {
            if (context.Random.Next(16) != 0) continue;

            var lx = context.Random.Next(16);
            var lz = context.Random.Next(16);
            var x = originX + lx;
            var z = originZ + lz;
            if (!TryFindSurface(column, lx, lz, out var surfaceY, out var surfaceId)) continue;

            TryFreezeWater(context, x, surfaceY, z, surfaceId);
            TryAccumulateSnow(context, x, surfaceY, z, surfaceId);
        }
    }

    private static void TryFreezeWater(RandomTickContext context, int x, int y, int z, int surfaceId)
    {
        if (Blocks.FluidOf(surfaceId) != FluidType.Water) return;
        if (Blocks.Catalog.States.Int(surfaceId, StateKeys.LiquidDepth) != 0) return;

        var env = context.World.Environment;
        if (!env.SkyExposed(x, y, z) || !env.FreezesAt(x, y, z) || env.BlockLight(x, y, z) > FreezeMaxBlockLight) return;
        if (!HasShoreNeighbour(context, x, y, z)) return;

        context.Aim(x, y, z, surfaceId);
        _ = context.TrySet(EnvironmentCause.Spread, x, y, z, Blocks.Ice);
    }

    private static void TryAccumulateSnow(RandomTickContext context, int x, int surfaceY, int z, int surfaceId)
    {
        var env = context.World.Environment;
        var maxLayers = Math.Clamp((int)MathF.Round(env.BiomeAt(x, z).SnowAccumulationMax * 8f), 0, 8);
        if (maxLayers <= 0) return;

        if (Blocks.IsSnowLayer(surfaceId))
        {
            var height = Blocks.Catalog.States.Int(surfaceId, StateKeys.SnowHeight);
            if (height >= maxLayers - 1) return;
            if (!env.IsSnowingAt(x, surfaceY, z) || env.BlockLight(x, surfaceY, z) > FreezeMaxBlockLight) return;

            var thicker = surfaceId;
            if (!Blocks.Catalog.States.TrySet(ref thicker, StateKeys.SnowHeight, height + 1)) return;
            context.Aim(x, surfaceY, z, surfaceId);
            _ = context.TrySet(EnvironmentCause.Spread, x, surfaceY, z, thicker);
            return;
        }

        var snowY = surfaceY + 1;
        if (snowY > context.World.Height.MaxY) return;
        if (!env.IsSnowingAt(x, snowY, z) || env.BlockLight(x, snowY, z) > FreezeMaxBlockLight) return;
        if (!BlockShapes.CanExist(context.World, x, snowY, z, Blocks.SnowLayer)) return;

        context.Aim(x, snowY, z, Blocks.Air);
        _ = context.TrySet(EnvironmentCause.Spread, x, snowY, z, Blocks.SnowLayer);
    }

    private static bool HasShoreNeighbour(RandomTickContext context, int x, int y, int z) =>
        IsNonWater(context, x + 1, y, z) ||
        IsNonWater(context, x - 1, y, z) ||
        IsNonWater(context, x, y, z + 1) ||
        IsNonWater(context, x, y, z - 1);

    private static bool IsNonWater(RandomTickContext context, int x, int y, int z) =>
        context.TryGetBlock(x, y, z, out var id) && Blocks.FluidOf(id) != FluidType.Water;

    internal static bool TryFindSurface(WorldColumn column, int lx, int lz, out int surfaceY, out int surfaceId)
    {
        for (var s = column.SectionCount - 1; s >= 0; s--)
        {
            if (column.SectionAt(s) is not { } section) continue;
            var baseY = column.Height.MinY + (s << 4);
            for (var ly = 15; ly >= 0; ly--)
            {
                var id = section.Get(Section.IndexOf(lx, ly, lz));
                if (Blocks.IsAir(id)) continue;
                // Passable plants/flowers sit above their supporting ground; stop on snow layers, fluids and solid blocks.
                if (!Blocks.IsSnowLayer(id) && !Blocks.IsFluid(id) && Blocks.IsPassableDecoration(id)) continue;
                surfaceY = baseY + ly;
                surfaceId = id;
                return true;
            }
        }

        surfaceY = column.Height.MinY;
        surfaceId = Blocks.Air;
        return false;
    }
}
