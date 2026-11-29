using Zenith.Ecs;

namespace Zenith.Gameplay.Entities;

/// <summary>
/// Chunk-bucketed candidates of every living mob, the mob counterpart of <see cref="PlayerSpatialIndex"/> (ADR §193). Projectiles,
/// lightning, potion splashes, lingering clouds and explosions ask it which mobs are near a point instead of scanning every mob. It is built
/// at most once per tick, by the first query of the tick, so every consumer that tick shares one snapshot. Like the player index it only
/// narrows "which mobs are spatially near": callers still check each candidate's live position, health and corpse state.
/// </summary>
sealed class ActorSpatialIndex(EntityRuntime stores)
{
    private readonly ChunkSpatialIndex<EntityId> _index = new();
    private ulong _builtAt = ulong.MaxValue;

    /// <summary>The mobs bucketed within <paramref name="radius"/> of (x, z), from this tick's snapshot.</summary>
    public ChunkSpatialIndex<EntityId>.NearbyEnumerable Near(float x, float z, float radius, ulong tick)
    {
        if (_builtAt != tick) Rebuild(tick);
        return _index.EnumerateNearby(x, z, radius);
    }

    private void Rebuild(ulong tick)
    {
        _index.Clear();
        foreach (var id in Query.With(stores.Health, stores.Positions))
            if (stores.Positions.TryGet(id, out var pos))
                _index.Insert(id, pos.X, pos.Z);
        _builtAt = tick;
    }
}
