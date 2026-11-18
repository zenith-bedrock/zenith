using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Text.Json;
using Zenith.Gameplay.Inventory;
using Zenith.Nbt;
using Zenith.World;

namespace Zenith.Gameplay.Survival;

/// <summary>One row of <c>data/potions.json</c>: Bedrock potion metadata id (<c>0..42</c>), canonical name, and configured status effects.</summary>
sealed record PotionDefinition(int Id, string Name, IReadOnlyList<EffectSpec> Effects);

/// <summary>
/// Vanilla Bedrock potion definitions loaded from embedded <c>data/potions.json</c> (plan 005 phase H).
/// Validated at load against <see cref="EffectTable.Default"/> so every named effect is guaranteed to exist.
/// </summary>
sealed class PotionTable
{
    public const string ResourceName = "potions.json";
    public const int WaterId = 0;
    public const int FirstEffectPotionId = 5;

    private static readonly Lazy<PotionTable> Loaded = new(() =>
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"Embedded resource '{ResourceName}' not found.");
        return Parse(stream, EffectTable.Default);
    });

    public static PotionTable Default => Loaded.Value;

    private readonly Dictionary<int, PotionDefinition> _byId;
    private readonly Dictionary<string, PotionDefinition> _byName;

    private PotionTable(Dictionary<int, PotionDefinition> byId, Dictionary<string, PotionDefinition> byName)
    {
        _byId = byId;
        _byName = byName;
    }

    public IReadOnlyCollection<PotionDefinition> Definitions => _byId.Values;

    public PotionDefinition Of(int id) => _byId[id];

    public bool TryGet(int id, [NotNullWhen(true)] out PotionDefinition? definition) =>
        _byId.TryGetValue(id, out definition);

    public bool TryFind(string name, [NotNullWhen(true)] out PotionDefinition? definition) =>
        _byName.TryGetValue(name, out definition);

    public static PotionTable Parse(Stream json, EffectTable effects)
    {
        using var doc = JsonDocument.Parse(json);
        var byId = new Dictionary<int, PotionDefinition>();
        var byName = new Dictionary<string, PotionDefinition>(StringComparer.Ordinal);

        foreach (var node in doc.RootElement.GetProperty("potions").EnumerateArray())
        {
            var id = node.GetProperty("id").GetInt32();
            if (id < 0 || id > StackId.MaxAux)
                throw Invalid($"potion id {id} is outside valid aux range");

            var name = node.GetProperty("name").GetString();
            if (string.IsNullOrWhiteSpace(name))
                throw Invalid($"potion id {id} has no name");
            if (byId.ContainsKey(id))
                throw Invalid($"potion id {id} is listed twice");
            if (byName.ContainsKey(name))
                throw Invalid($"potion '{name}' is listed twice");

            var specs = new List<EffectSpec>();
            foreach (var e in node.GetProperty("effects").EnumerateArray())
            {
                var effectName = e.GetProperty("effect").GetString() ?? "";
                if (!effects.TryFind(effectName, out var effectDef))
                    throw Invalid($"potion '{name}' references unknown effect '{effectName}'");
                var amplifier = e.GetProperty("amplifier").GetInt32();
                var durationTicks = e.GetProperty("durationTicks").GetInt32();
                if (amplifier < 0 || durationTicks < 0)
                    throw Invalid($"potion '{name}' has negative amplifier or duration");
                specs.Add(new EffectSpec(effectDef.Type, amplifier, durationTicks));
            }

            var definition = new PotionDefinition(id, name, specs);
            byId[id] = definition;
            byName[name] = definition;
        }

        if (!byId.TryGetValue(WaterId, out var water) || water.Name != "water")
            throw Invalid("potion id 0 must be 'water'");

        return new PotionTable(byId, byName);
    }

    private static InvalidDataException Invalid(string reason) =>
        new($"{ResourceName}: {reason}.");
}

/// <summary>
/// Resolves and constructs potion and tipped-arrow <see cref="StackId"/> identities.
/// Bedrock wire encodes potion type in <see cref="StackId.Aux"/> (<c>id</c> on bottles, <c>id + 1</c> on tipped arrows);
/// stacks carrying an explicit <c>"Potion"</c> tag in <see cref="ItemUserData"/> also resolve seamlessly.
/// </summary>
static class PotionItems
{
    public const string PotionTagKey = "Potion";

    public static bool IsBottleItemName(string itemName) =>
        itemName is ItemNames.Potion or ItemNames.SplashPotion or ItemNames.LingeringPotion;

    public static bool TryResolveBottle(
        ItemPalette palette,
        StackId stackId,
        [NotNullWhen(true)] out string? bottleItemName,
        [NotNullWhen(true)] out PotionDefinition? potion)
    {
        bottleItemName = null;
        potion = null;
        if (!stackId.IsItem || !palette.TryGetName(stackId.Value, out var name) || !IsBottleItemName(name))
            return false;

        bottleItemName = name;
        if (stackId.Data.TagBase64 is { } tagBase64 && TryReadPotionTag(tagBase64, out potion))
            return true;

        return PotionTable.Default.TryGet(stackId.Aux, out potion);
    }

    public static bool TryResolveTippedArrow(
        ItemPalette palette,
        StackId stackId,
        [NotNullWhen(true)] out PotionDefinition? potion)
    {
        potion = null;
        if (!stackId.IsItem || !palette.TryGetName(stackId.Value, out var name) || name != ItemNames.Arrow)
            return false;

        if (stackId.Data.TagBase64 is { } tagBase64 &&
            TryReadPotionTag(tagBase64, out var tagged) &&
            tagged.Effects.Count > 0)
        {
            potion = tagged;
            return true;
        }

        if (stackId.Aux >= PotionTable.FirstEffectPotionId + 1 &&
            PotionTable.Default.TryGet(stackId.Aux - 1, out var byAux) &&
            byAux.Effects.Count > 0)
        {
            potion = byAux;
            return true;
        }

        return false;
    }

    /// <summary>Attaches a <c>"Potion"</c> string tag in <see cref="ItemUserData"/> while preserving <see cref="StackId.Aux"/> and wear.</summary>
    public static StackId WithPotionTag(StackId stackId, string potionName)
    {
        if (!stackId.IsItem)
            throw new ArgumentException("Only item stacks can carry a Potion tag.", nameof(stackId));
        var normalized = NormalizePotionName(potionName);
        if (!PotionTable.Default.TryFind(normalized, out _))
            throw new ArgumentException($"Unknown potion '{potionName}'.", nameof(potionName));

        var compound = new NbtCompound();
        if (stackId.Data.TagBase64 is { } existing)
        {
            var decoded = NbtCodec.Decode(Convert.FromBase64String(existing), NbtEncoding.LittleEndian);
            if (decoded.Root.Tag.TryGetCompound(out var prev))
            {
                foreach (var entry in prev.Entries)
                    compound.Set(entry.Key, entry.Value);
            }
        }

        compound.SetString(PotionTagKey, normalized);
        var b64 = Convert.ToBase64String(NbtCodec.Encode(new NbtNamedTag("", NbtTag.Compound(compound)), NbtEncoding.LittleEndian));
        return new StackId(StackKind.Item, stackId.Value, stackId.Aux, new ItemUserData(stackId.Damage, b64));
    }

    private static bool TryReadPotionTag(string tagBase64, [NotNullWhen(true)] out PotionDefinition? potion)
    {
        potion = null;
        var decoded = NbtCodec.Decode(Convert.FromBase64String(tagBase64), NbtEncoding.LittleEndian);
        if (!decoded.Root.Tag.TryGetCompound(out var compound) || !compound.TryGet(PotionTagKey, out var tag))
            return false;

        if (tag.TryGetString(out var rawName))
            return PotionTable.Default.TryFind(NormalizePotionName(rawName), out potion);
        if (tag.TryGetInt(out var rawId))
            return PotionTable.Default.TryGet(rawId, out potion);
        return false;
    }

    private static string NormalizePotionName(string name) =>
        name.StartsWith(ItemNames.Namespace, StringComparison.Ordinal)
            ? name[ItemNames.Namespace.Length..]
            : name;
}
