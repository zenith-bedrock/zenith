using System.Collections.Frozen;
using System.Text.Json;

namespace Zenith.World;

/// <summary>
/// What a stock BDS reports about one item type (ADR §186). <see cref="MaxDurability"/> is 0 for an item that does not wear;
/// <see cref="Enchantments"/> are the enchantments BDS lets it take (empty when none, ADR §189).
/// </summary>
readonly record struct ItemFact(FrozenSet<string> Tags, int MaxStack, int MaxDurability, FrozenSet<string> Enchantments)
{
    public bool HasTag(string tag) => Tags.Contains(tag);
}

/// <summary>
/// The item facts of <c>data/vanilla_items.json</c>, read from a stock BDS by <c>bedrock-data vanilla-dump</c> (ADR §186): tags, max stack
/// size and max durability by item name. Tool kinds and tiers, recipe tags, stack capacities and durability are all read from here.
/// An item BDS does not list as an item type (a block-only item such as a double slab) has no tags, stacks to 64 and does not wear.
/// Like <see cref="ItemPalette.Current"/> it is one immutable, process-wide table that <c>ServerResources.Load</c> sets; nothing loads it
/// lazily.
/// </summary>
sealed class VanillaItems
{
    public const string ResourceName = "vanilla_items.json";
    public const int DefaultMaxStack = 64;

    private static volatile VanillaItems? _current;
    private readonly FrozenDictionary<string, ItemFact> _byName;

    private VanillaItems(FrozenDictionary<string, ItemFact> byName, FrozenDictionary<string, int> enchantments)
    {
        _byName = byName;
        Enchantments = enchantments;
    }

    /// <summary>Every enchantment BDS registers, by its name without namespace (<c>silk_touch</c>), with its max level (ADR §189).</summary>
    public FrozenDictionary<string, int> Enchantments { get; }

    /// <summary>Whether BDS lets <paramref name="item"/> take <paramref name="enchantment"/>.</summary>
    public bool Accepts(string item, string enchantment) => _byName.TryGetValue(item, out var fact) && fact.Enchantments.Contains(enchantment);

    public static VanillaItems Current => _current
        ?? throw new InvalidOperationException("The vanilla item facts are not loaded: ServerResources.Load sets them (a test calls VanillaItems.EnsureLoaded).");

    public static void SetCurrent(VanillaItems items) => _current = items ?? throw new ArgumentNullException(nameof(items));

    /// <summary>Tests and tools that do not boot a server: load the embedded table, explicitly.</summary>
    public static void EnsureLoaded()
    {
        if (_current is null) SetCurrent(LoadEmbedded());
    }

    public IEnumerable<string> Names => _byName.Keys;

    public bool TryGet(string name, out ItemFact fact) => _byName.TryGetValue(name, out fact);

    public bool HasTag(string name, string tag) => _byName.TryGetValue(name, out var fact) && fact.HasTag(tag);

    public int MaxStackOf(string name) => _byName.TryGetValue(name, out var fact) ? fact.MaxStack : DefaultMaxStack;

    public int MaxDurabilityOf(string name) => _byName.TryGetValue(name, out var fact) ? fact.MaxDurability : 0;

    /// <summary>The digging tool an item is, from its tags (<c>minecraft:is_pickaxe</c>, <c>minecraft:netherite_tier</c>…).</summary>
    public ToolInfo ToolOf(string name) => _byName.TryGetValue(name, out var fact) ? ToolInfo.FromTags(fact.Tags) : ToolInfo.None;

    public static VanillaItems LoadEmbedded(System.Reflection.Assembly? assembly = null)
    {
        assembly ??= typeof(VanillaItems).Assembly;
        using var stream = assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"Embedded resource '{ResourceName}' not found.");
        return FromJsonStream(stream);
    }

    public static VanillaItems FromJsonStream(Stream stream)
    {
        using var doc = JsonDocument.Parse(stream);
        if (!doc.RootElement.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException($"{ResourceName} missing object 'items'.");

        var map = new Dictionary<string, ItemFact>(StringComparer.Ordinal);
        foreach (var item in items.EnumerateObject())
        {
            var row = item.Value;
            var tags = row.TryGetProperty("tags", out var t)
                ? t.EnumerateArray().Select(e => e.GetString()!).ToFrozenSet(StringComparer.Ordinal)
                : FrozenSet<string>.Empty;
            var maxStack = row.TryGetProperty("max_stack", out var s) ? s.GetInt32() : DefaultMaxStack;
            if (maxStack is < 1 or > DefaultMaxStack) throw new InvalidOperationException($"{ResourceName}: '{item.Name}' max_stack {maxStack}.");
            var durability = row.TryGetProperty("max_durability", out var d) ? d.GetInt32() : 0;
            if (durability < 0) throw new InvalidOperationException($"{ResourceName}: '{item.Name}' max_durability {durability}.");
            var accepted = row.TryGetProperty("enchantments", out var en)
                ? en.EnumerateArray().Select(e => e.GetString()!).ToFrozenSet(StringComparer.Ordinal)
                : FrozenSet<string>.Empty;
            map.Add(item.Name, new ItemFact(tags, maxStack, durability, accepted));
        }

        var enchantments = new Dictionary<string, int>(StringComparer.Ordinal);
        if (doc.RootElement.TryGetProperty("enchantments", out var list))
            foreach (var e in list.EnumerateObject())
            {
                var max = e.Value.GetInt32();
                if (max < 1) throw new InvalidOperationException($"{ResourceName}: enchantment '{e.Name}' max level {max}.");
                enchantments.Add(e.Name, max);
            }
        foreach (var (name, fact) in map)
            foreach (var e in fact.Enchantments)
                if (!enchantments.ContainsKey(e)) throw new InvalidOperationException($"{ResourceName}: '{name}' accepts unknown enchantment '{e}'.");
        return new VanillaItems(map.ToFrozenDictionary(StringComparer.Ordinal), enchantments.ToFrozenDictionary(StringComparer.Ordinal));
    }
}
