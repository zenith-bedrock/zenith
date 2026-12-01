using System.Collections.Frozen;
using System.Text.Json;
using Zenith.Nbt;

namespace Zenith.World;

/// <summary>One enchantment (ADR §189): its BDS name, its wire id (an item's <c>ench</c> NBT entry), and its max level.</summary>
sealed record EnchantmentType(string Name, short Id, int MaxLevel);

/// <summary>An enchantment on a stack, at a level.</summary>
readonly record struct EnchantmentLevel(EnchantmentType Type, int Level);

/// <summary>The names code refers to, as BDS spells them.</summary>
static class EnchantmentNames
{
    public const string SilkTouch = "silk_touch";
    public const string Fortune = "fortune";
    public const string Flame = "flame";
    public const string FireAspect = "fire_aspect";
    public const string Efficiency = "efficiency";
    public const string Unbreaking = "unbreaking";

    // ADR §406: what the armour, the weapons and the tools do with them.
    public const string Protection = "protection";
    public const string FireProtection = "fire_protection";
    public const string FeatherFalling = "feather_falling";
    public const string BlastProtection = "blast_protection";
    public const string ProjectileProtection = "projectile_protection";
    public const string Sharpness = "sharpness";
    public const string Smite = "smite";
    public const string BaneOfArthropods = "bane_of_arthropods";
    public const string Power = "power";
    public const string Infinity = "infinity";
    public const string Multishot = "multishot";
    public const string QuickCharge = "quick_charge";
    public const string Piercing = "piercing";
}

/// <summary>
/// Every enchantment (ADR §189): names, max levels and which items take them from what BDS reports (<see cref="VanillaItems"/>), wire ids
/// from <c>data/enchantment_ids.json</c>. One immutable, process-wide table that <c>ServerResources.Load</c> sets.
/// </summary>
sealed class EnchantmentRegistry
{
    public const string ResourceName = "enchantment_ids.json";

    private static volatile EnchantmentRegistry? _current;
    private readonly FrozenDictionary<string, EnchantmentType> _byName;
    private readonly FrozenDictionary<short, EnchantmentType> _byId;

    private EnchantmentRegistry(FrozenDictionary<string, EnchantmentType> byName)
    {
        _byName = byName;
        _byId = byName.Values.ToFrozenDictionary(e => e.Id);
    }

    public static EnchantmentRegistry Current => _current
        ?? throw new InvalidOperationException("The enchantments are not loaded: ServerResources.Load loads them (a test calls EnchantmentRegistry.SetCurrent).");

    public static void SetCurrent(EnchantmentRegistry registry) => _current = registry ?? throw new ArgumentNullException(nameof(registry));

    public IEnumerable<EnchantmentType> All => _byName.Values;

    public bool TryGet(string name, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out EnchantmentType? type) =>
        _byName.TryGetValue(name, out type);

    public EnchantmentType Require(string name) =>
        _byName.TryGetValue(name, out var type) ? type : throw new KeyNullException(name);

    public bool TryGet(short id, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out EnchantmentType? type) => _byId.TryGetValue(id, out type);

    /// <summary>Builds the table: every enchantment BDS lists must have a wire id, and every id must be one BDS lists, once.</summary>
    public static EnchantmentRegistry Load(VanillaItems items, System.Reflection.Assembly? assembly = null)
    {
        assembly ??= typeof(EnchantmentRegistry).Assembly;
        using var stream = assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"Embedded resource '{ResourceName}' not found.");
        using var doc = JsonDocument.Parse(stream);
        var ids = new Dictionary<string, short>(StringComparer.Ordinal);
        foreach (var entry in doc.RootElement.GetProperty("ids").EnumerateObject())
            ids.Add(entry.Name, entry.Value.GetInt16());
        if (ids.Values.Distinct().Count() != ids.Count) throw new InvalidDataException($"{ResourceName}: two enchantments share a wire id.");

        var byName = new Dictionary<string, EnchantmentType>(StringComparer.Ordinal);
        foreach (var (name, maxLevel) in items.Enchantments)
        {
            if (!ids.TryGetValue(name, out var id)) throw new InvalidDataException($"{ResourceName}: no wire id for the BDS enchantment '{name}'.");
            byName.Add(name, new EnchantmentType(name, id, maxLevel));
        }
        foreach (var name in ids.Keys)
            if (!byName.ContainsKey(name)) throw new InvalidDataException($"{ResourceName}: '{name}' is not an enchantment BDS lists.");
        return new EnchantmentRegistry(byName.ToFrozenDictionary(StringComparer.Ordinal));
    }

    private sealed class KeyNullException(string name) : KeyNotFoundException($"No enchantment named '{name}'.");
}

/// <summary>
/// A stack's enchantments, read from and written to its user-data NBT (the <c>ench</c> list of <c>{id, lvl}</c> shorts BDS uses, ADR
/// §189), so they travel and persist with the stack as its NBT already did. A stack without user data has none, at no cost.
/// </summary>
static class ItemEnchantments
{
    private const string ListKey = "ench";

    /// <summary>The enchantments on <paramref name="stack"/>; ids this build does not know are skipped.</summary>
    public static IReadOnlyList<EnchantmentLevel> Of(StackId stack, EnchantmentRegistry registry)
    {
        if (!TryReadList(stack, out var list)) return [];
        var result = new List<EnchantmentLevel>(list.Count);
        foreach (var (id, level) in Entries(list))
            if (registry.TryGet(id, out var type)) result.Add(new EnchantmentLevel(type, level));
        return result;
    }

    /// <summary>
    /// The level of the enchantment named <paramref name="name"/> on <paramref name="stack"/> (ADR §406); 0 when it has none. A stack with no
    /// user data answers without the table, so the common case costs nothing.
    /// </summary>
    public static int LevelOf(StackId stack, string name) =>
        stack.Data.TagBase64 is null || !EnchantmentRegistry.Current.TryGet(name, out var type) ? 0 : LevelOf(stack, type);

    /// <summary>The level of one enchantment on <paramref name="stack"/>; 0 when it has none.</summary>
    public static int LevelOf(StackId stack, EnchantmentType type)
    {
        if (!TryReadList(stack, out var list)) return 0;
        foreach (var (id, level) in Entries(list))
            if (id == type.Id) return level;
        return 0;
    }

    /// <summary>
    /// <paramref name="stack"/> with <paramref name="type"/> at <paramref name="level"/> (0 removes it); every other tag is kept. Only an
    /// item stack carries user data, so a block stack is refused.
    /// </summary>
    public static StackId With(StackId stack, EnchantmentType type, int level)
    {
        if (!stack.IsItem) throw new ArgumentException("Only an item stack carries enchantments.", nameof(stack));
        if (level < 0 || level > short.MaxValue) throw new ArgumentOutOfRangeException(nameof(level), level, "level must be 0..32767");

        var root = ReadRoot(stack) ?? new NbtCompound();
        var list = new NbtList(NbtType.Compound);
        if (root.TryGetList(ListKey, out var existing))
            foreach (var (id, l) in Entries(existing))
                if (id != type.Id) list.Add(NbtTag.Compound(Entry(id, l)));
        if (level > 0) list.Add(NbtTag.Compound(Entry(type.Id, level)));

        _ = root.Remove(ListKey);
        if (list.Count > 0) root.SetList(ListKey, list);
        var tag = root.Count == 0 ? null
            : Convert.ToBase64String(NbtCodec.Encode(new NbtNamedTag("", NbtTag.Compound(root)), NbtEncoding.LittleEndian));
        return new StackId(stack.Kind, stack.Value, stack.Aux, new ItemUserData(stack.Damage, tag));
    }

    private static NbtCompound Entry(short id, int level) =>
        new NbtCompound().SetShort("id", id).SetShort("lvl", (short)level);

    private static bool TryReadList(StackId stack, out NbtList list)
    {
        list = null!;
        return ReadRoot(stack) is { } root && root.TryGetList(ListKey, out list);
    }

    private static NbtCompound? ReadRoot(StackId stack)
    {
        if (stack.Data.TagBase64 is not { } tag) return null;
        var decoded = NbtCodec.Decode(Convert.FromBase64String(tag), NbtEncoding.LittleEndian);
        return decoded.Root.Tag.TryGetCompound(out var root) ? root : null;
    }

    private static IEnumerable<(short Id, int Level)> Entries(NbtList list)
    {
        foreach (var tag in list.Items)
            if (tag.TryGetCompound(out var entry) && TryShort(entry, "id", out var id) && TryShort(entry, "lvl", out var level) && level > 0)
                yield return (id, level);
    }

    private static bool TryShort(NbtCompound compound, string key, out short value)
    {
        value = 0;
        foreach (var (name, tag) in compound.Entries)
        {
            if (name != key) continue;
            if (tag.TryGetShort(out value)) return true;
            // A save written by another tool may widen the shorts to ints.
            if (tag.TryGetInt(out var number) && number is >= short.MinValue and <= short.MaxValue)
            {
                value = (short)number;
                return true;
            }
        }
        return false;
    }
}
