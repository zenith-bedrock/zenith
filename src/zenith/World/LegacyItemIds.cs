using System.Collections.Frozen;
using System.Text.Json;

namespace Zenith.World;

/// <summary>
/// The protocol 2193 item network id → name table, frozen (ADR §185). Inventory and container blobs saved before items were saved by
/// name (SlotBlob v1–v5) recorded 2193 network ids; this table turns them back into names, which the current palette resolves.
/// It is migration data only: nothing else may use a numeric item id as a persistent identity.
/// </summary>
static class LegacyItemIds
{
    public const string EmbeddedLogicalName = "legacy/item_ids_2193.json";

    private static readonly Lazy<FrozenDictionary<int, string>> Names = new(Load);

    public static bool TryGetName(int legacyNetworkId, out string name) => Names.Value.TryGetValue(legacyNetworkId, out name!);

    private static FrozenDictionary<int, string> Load()
    {
        using var stream = typeof(LegacyItemIds).Assembly.GetManifestResourceStream(EmbeddedLogicalName)
            ?? throw new InvalidOperationException($"Embedded resource '{EmbeddedLogicalName}' is missing.");
        using var document = JsonDocument.Parse(stream);
        var items = document.RootElement.GetProperty("items");
        var names = new Dictionary<int, string>();
        foreach (var entry in items.EnumerateObject())
            names.Add(int.Parse(entry.Name, System.Globalization.CultureInfo.InvariantCulture), entry.Value.GetString()!);
        return names.ToFrozenDictionary();
    }
}
