using Zenith.World;

namespace Zenith.Gameplay.Inventory;

/// <summary>
/// Max durability per item network id, from the BDS item facts (<see cref="VanillaItems"/>, ADR §186). An item BDS reports no durability
/// for never wears. Built once per item palette by <c>ServerResources.Load</c>, which also publishes it as <see cref="Current"/> for the
/// static wear rules; a read before that throws.
/// </summary>
sealed class ItemDurability
{
    private static volatile ItemDurability? _current;
    private readonly Dictionary<int, int> _maxByItemId;

    private ItemDurability(Dictionary<int, int> maxByItemId) => _maxByItemId = maxByItemId;

    public static ItemDurability Current => _current
        ?? throw new InvalidOperationException("The durability table is not loaded: ServerResources.Load builds it (a test calls ItemDurability.Load).");

    /// <summary>Builds the table for <paramref name="palette"/> and publishes it as <see cref="Current"/>.</summary>
    public static ItemDurability Load(ItemPalette palette, VanillaItems items)
    {
        var table = Create(palette, items);
        _current = table;
        return table;
    }

    public static ItemDurability Create(ItemPalette palette, VanillaItems items)
    {
        var map = new Dictionary<int, int>();
        foreach (var entry in palette.Entries)
        {
            var max = items.MaxDurabilityOf(entry.Name);
            if (max > 0) map.Add(entry.NetworkId, max);
        }
        return new ItemDurability(map);
    }

    public int Count => _maxByItemId.Count;

    /// <summary>The max durability of the item stack <paramref name="id"/>; false for blocks and items that do not wear.</summary>
    public bool TryGetMax(StackId id, out int max)
    {
        max = 0;
        return !id.IsBlock && _maxByItemId.TryGetValue(id.Value, out max);
    }
}
