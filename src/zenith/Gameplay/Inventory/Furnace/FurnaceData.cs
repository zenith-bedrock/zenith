using System.Collections.Frozen;
using System.Text.Json;
using Zenith.World;

namespace Zenith.Gameplay.Inventory;

/// <summary>
/// One kind of furnace (ADR §188): its blocks (unlit and lit), the recipe station it uses, how long an item cooks, and its wire window
/// type and ingredient container. The furnace, the blast furnace and the smoker are one implementation over these rows.
/// </summary>
sealed record FurnaceType(string Block, string LitBlock, string Station, short CookTicks, Zenith.Gameplay.Ports.WindowKind Window, byte IngredientWire)
{
    public static readonly FurnaceType Furnace = new("minecraft:furnace", "minecraft:lit_furnace", "furnace", 200, Zenith.Gameplay.Ports.WindowKind.Furnace, 25);
    public static readonly FurnaceType BlastFurnace = new("minecraft:blast_furnace", "minecraft:lit_blast_furnace", "blast_furnace", 100, Zenith.Gameplay.Ports.WindowKind.BlastFurnace, 45);
    public static readonly FurnaceType Smoker = new("minecraft:smoker", "minecraft:lit_smoker", "smoker", 100, Zenith.Gameplay.Ports.WindowKind.Smoker, 46);

    /// <summary>Wire container of the fuel slot and of the output slot (the same for every kind).</summary>
    public const byte FuelWire = 24;
    public const byte OutputWire = 26;

    private static readonly FurnaceType[] All = [Furnace, BlastFurnace, Smoker];

    /// <summary>The furnace kind of a block, and whether it is the lit one.</summary>
    public static bool TryOf(int runtimeId, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out FurnaceType? type, out bool lit)
    {
        type = null;
        lit = false;
        if (!Blocks.TryGetName(runtimeId, out var name)) return false;
        foreach (var candidate in All)
        {
            if (name == candidate.Block) { type = candidate; return true; }
            if (name == candidate.LitBlock) { type = candidate; lit = true; return true; }
        }
        return false;
    }

    public static bool IsFurnace(int runtimeId) => TryOf(runtimeId, out _, out _);
}

/// <summary>What smelts into what, and where (<c>data/furnace_recipes.json</c>, built from the BDS packs by <c>bedrock-data furnace-recipes</c>).</summary>
sealed class FurnaceRecipes
{
    public const string ResourceName = "furnace_recipes.json";
    public const string ExperienceResourceName = "furnace_experience.json";

    private readonly record struct Recipe(StackId Output, int Count, FrozenSet<string> Stations);

    private readonly FrozenDictionary<string, Recipe> _byInput;
    private readonly (string Tag, Recipe Recipe)[] _byTag;
    private readonly FrozenDictionary<StackId, float> _experience;
    private readonly ItemPalette _palette;

    private FurnaceRecipes(FrozenDictionary<string, Recipe> byInput, (string, Recipe)[] byTag, FrozenDictionary<StackId, float> experience,
        ItemPalette palette)
    {
        _byInput = byInput;
        _byTag = byTag;
        _experience = experience;
        _palette = palette;
    }

    public int Count => _byInput.Count + _byTag.Length;

    /// <summary>The item palette the recipes resolve against.</summary>
    public ItemPalette Palette => _palette;

    private static volatile FurnaceRecipes? _current;

    /// <summary>The recipe table <c>ServerResources.Load</c> loaded (a campfire click reads it); a read before that throws.</summary>
    public static FurnaceRecipes Current => _current
        ?? throw new InvalidOperationException("The furnace recipes are not loaded: ServerResources.Load loads them (a test calls FurnaceRecipes.SetCurrent).");

    public static void SetCurrent(FurnaceRecipes recipes) => _current = recipes ?? throw new ArgumentNullException(nameof(recipes));

    /// <summary>Experience one smelted <paramref name="output"/> earns (<c>data/furnace_experience.json</c>); every recipe output has one.</summary>
    public float ExperienceOf(StackId output) => _experience.GetValueOrDefault(output);

    /// <summary>What <paramref name="input"/> smelts into at <paramref name="station"/>; false when it does not smelt there.</summary>
    public bool TryMatch(StackId input, string station, out StackId output, out int count)
    {
        output = default;
        count = 0;
        if (!TryNameOf(input, _palette, out var name)) return false;
        if (_byInput.TryGetValue(name, out var recipe) && recipe.Stations.Contains(station))
        {
            (output, count) = (recipe.Output, recipe.Count);
            return true;
        }
        foreach (var (tag, tagged) in _byTag)
            if (tagged.Stations.Contains(station) && VanillaItems.Current.HasTag(name, tag))
            {
                (output, count) = (tagged.Output, tagged.Count);
                return true;
            }
        return false;
    }

    public static bool TryNameOf(StackId id, ItemPalette palette, out string name)
    {
        name = "";
        if (id.IsEmpty) return false;
        return id.IsBlock ? Blocks.TryGetName(id.Value, out name) : palette.TryGetName(id.Value, out name);
    }

    /// <summary>The stack an item name gives: a block item is its block's stack, anything else the item.</summary>
    public static StackId StackOf(string name, ItemPalette palette) =>
        Blocks.TryGetDefaultRuntimeId(name, out var rid) ? StackId.FromBlock(rid) : StackId.FromItem(palette.Require(name));

    public static FurnaceRecipes LoadEmbedded(ItemPalette palette)
    {
        using var stream = typeof(FurnaceRecipes).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"Embedded resource '{ResourceName}' not found.");
        using var doc = JsonDocument.Parse(stream);
        var experienceByName = LoadExperience();
        var byInput = new Dictionary<string, Recipe>(StringComparer.Ordinal);
        var byTag = new List<(string, Recipe)>();
        var experience = new Dictionary<StackId, float>();
        foreach (var row in doc.RootElement.GetProperty("recipes").EnumerateArray())
        {
            var outputName = row.GetProperty("output").GetString()!;
            if (!experienceByName.TryGetValue(outputName, out var points))
                throw new InvalidDataException($"{ExperienceResourceName}: no experience for the furnace output '{outputName}'.");
            var recipe = new Recipe(
                StackOf(outputName, palette),
                row.TryGetProperty("count", out var c) ? c.GetInt32() : 1,
                row.GetProperty("stations").EnumerateArray().Select(s => s.GetString()!).ToFrozenSet(StringComparer.Ordinal));
            experience[recipe.Output] = points;
            if (row.TryGetProperty("input_tag", out var tag)) byTag.Add((tag.GetString()!, recipe));
            else byInput.Add(row.GetProperty("input").GetString()!, recipe);
        }
        return new FurnaceRecipes(byInput.ToFrozenDictionary(StringComparer.Ordinal), [.. byTag], experience.ToFrozenDictionary(), palette);
    }

    private static Dictionary<string, float> LoadExperience()
    {
        using var stream = typeof(FurnaceRecipes).Assembly.GetManifestResourceStream(ExperienceResourceName)
            ?? throw new InvalidOperationException($"Embedded resource '{ExperienceResourceName}' not found.");
        using var doc = JsonDocument.Parse(stream);
        var byName = new Dictionary<string, float>(StringComparer.Ordinal);
        foreach (var row in doc.RootElement.GetProperty("experience").EnumerateObject())
        {
            var points = row.Value.GetSingle();
            if (!(points >= 0)) throw new InvalidDataException($"{ExperienceResourceName}: '{row.Name}' has negative experience.");
            byName.Add(row.Name, points);
        }
        return byName;
    }
}

/// <summary>How long each fuel burns (<c>data/furnace_fuels.json</c>, hand-authored from PocketMine's Bedrock values; ADR §188).</summary>
sealed class FurnaceFuels
{
    public const string ResourceName = "furnace_fuels.json";

    private static volatile FurnaceFuels? _current;
    private readonly FrozenDictionary<string, short> _byName;
    private readonly (string Tag, short Ticks)[] _byTag;
    private readonly ItemPalette _palette;

    /// <summary>The fuel table <c>ServerResources.Load</c> loaded (the fuel slot's accept rule reads it); a read before that throws.</summary>
    public static FurnaceFuels Current => _current
        ?? throw new InvalidOperationException("The furnace fuels are not loaded: ServerResources.Load loads them (a test calls FurnaceFuels.SetCurrent).");

    public static void SetCurrent(FurnaceFuels fuels) => _current = fuels ?? throw new ArgumentNullException(nameof(fuels));

    private FurnaceFuels(FrozenDictionary<string, short> byName, (string, short)[] byTag, ItemPalette palette)
    {
        _byName = byName;
        _byTag = byTag;
        _palette = palette;
    }

    /// <summary>Ticks one of <paramref name="id"/> burns; 0 when it is not a fuel.</summary>
    public short TicksOf(StackId id)
    {
        if (!FurnaceRecipes.TryNameOf(id, _palette, out var name)) return 0;
        if (_byName.TryGetValue(name, out var ticks)) return ticks;
        foreach (var (tag, tagged) in _byTag)
            if (VanillaItems.Current.HasTag(name, tag)) return tagged;
        return 0;
    }

    /// <summary>What a burnt fuel leaves in the fuel slot (a lava bucket leaves its bucket).</summary>
    public StackId RemainderOf(StackId id) =>
        FurnaceRecipes.TryNameOf(id, _palette, out var name) && name == ItemNames.LavaBucket ? FurnaceRecipes.StackOf(ItemNames.Bucket, _palette) : default;

    public static FurnaceFuels LoadEmbedded(ItemPalette palette)
    {
        using var stream = typeof(FurnaceFuels).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"Embedded resource '{ResourceName}' not found.");
        using var doc = JsonDocument.Parse(stream);
        var byName = new Dictionary<string, short>(StringComparer.Ordinal);
        foreach (var item in doc.RootElement.GetProperty("items").EnumerateObject())
        {
            if (!palette.TryGet(item.Name, out _)) throw new InvalidDataException($"{ResourceName}: '{item.Name}' is not an item.");
            byName.Add(item.Name, item.Value.GetInt16());
        }
        var byTag = doc.RootElement.GetProperty("tags").EnumerateObject().Select(t => (t.Name, t.Value.GetInt16())).ToArray();
        return new FurnaceFuels(byName.ToFrozenDictionary(StringComparer.Ordinal), byTag, palette);
    }
}
