using System.Collections.Frozen;

namespace Zenith.World;

/// <summary>
/// Item capacity, independent of where a stack is held (ADR §160), as BDS reports it (<see cref="VanillaItems"/>, ADR §186). Built once per
/// item palette by <c>ServerResources.Load</c>; a read before that throws instead of indexing another palette.
/// </summary>
static class ItemStackLimits
{
    public const int Default = VanillaItems.DefaultMaxStack;

    private sealed record Table(FrozenDictionary<int, int> ByItemId, VanillaItems Items);

    private static volatile Table? _table;

    public static void Load(ItemPalette palette, VanillaItems items)
    {
        var byItemId = palette.Entries
            .Where(e => items.MaxStackOf(e.Name) != Default)
            .ToFrozenDictionary(e => (int)e.NetworkId, e => items.MaxStackOf(e.Name));
        _table = new Table(byItemId, items);
    }

    private static Table Current => _table
        ?? throw new InvalidOperationException("The stack capacities are not loaded: ServerResources.Load builds them (a test calls ItemStackLimits.Load).");

    public static int For(StackId id)
    {
        var table = Current;
        if (id.IsBlock)
            return Blocks.TryGetName(id.Value, out var name) ? table.Items.MaxStackOf(name) : Default;
        return table.ByItemId.GetValueOrDefault(id.Value, Default);
    }

    /// <summary>Old oversized stacks may drain in place, never grow or move oversized.</summary>
    public static bool CanReplace(Player.InventorySlot previous, Player.InventorySlot next) =>
        next.IsEmpty || (next.Count <= Default && (next.Count <= For(next.Id) ||
            (!previous.IsEmpty && previous.Id == next.Id && next.Count <= previous.Count)));
}
