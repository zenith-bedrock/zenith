namespace Zenith.World;

/// <summary>
/// Typed access to one kind of <see cref="BlockEntity"/> stored inside each <see cref="WorldColumn"/> (plan 005 phase F).
/// Generalises <see cref="ChestStore"/> so chests, brewing stands and future tile-backed blocks share cell lookup,
/// creation, removal and dirty tracking without a side table outside the column.
/// </summary>
sealed class BlockEntityStore<T>(World world, Func<T> create) where T : BlockEntity
{
    public World World => world;

    public bool TryGet(int x, int y, int z, out T entity) => world.TryGetBlockEntity(x, y, z, out entity);

    /// <summary>Returns the existing entity at the cell, or creates and attaches a fresh one when none is there.</summary>
    public T Ensure(int x, int y, int z)
    {
        if (world.TryGetBlockEntity<T>(x, y, z, out var existing))
            return existing;

        var created = create();
        world.SetBlockEntity(x, y, z, created);
        return created;
    }

    public bool TryRemove(int x, int y, int z, out T entity)
    {
        if (world.RemoveBlockEntity(x, y, z, out var removed) && removed is T typed)
        {
            entity = typed;
            return true;
        }

        entity = null!;
        return false;
    }

    public void MarkDirty(int x, int z) => world.MarkBlockEntityDirty(x, z);
}
