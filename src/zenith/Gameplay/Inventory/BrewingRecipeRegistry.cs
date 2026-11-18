using System.Reflection;
using System.Text.Json;
using Zenith.Gameplay.Survival;
using Zenith.Player;
using Zenith.World;

namespace Zenith.Gameplay.Inventory;

/// <summary>One potion-type brewing rule (<c>input potion + reagent item -&gt; output potion</c>, keeping the bottle form).</summary>
sealed record BrewingMixRecipe(int InputPotionId, string ReagentName, short ReagentItemId, int OutputPotionId);

/// <summary>One bottle-container brewing rule (<c>potion + gunpowder -&gt; splash_potion</c>, preserving the potion id).</summary>
sealed record BrewingContainerRecipe(
    string InputItemName, short InputItemId,
    string ReagentName, short ReagentItemId,
    string OutputItemName, short OutputItemId);

/// <summary>
/// Data-driven brewing stand recipes loaded from embedded <c>data/brewing_recipes.json</c> (plan 005 phase H).
/// Validated at load against <see cref="PotionTable"/> and <see cref="ItemPalette"/>; single source of truth for both
/// <c>BrewingStandSystem</c> and <c>CraftingDataPacket</c>'s potion/container mix lists.
/// </summary>
sealed class BrewingRecipeRegistry
{
    public const string ResourceName = "brewing_recipes.json";

    private readonly ItemPalette _palette;
    private readonly List<BrewingMixRecipe> _mixes;
    private readonly List<BrewingContainerRecipe> _containers;
    private readonly HashSet<int> _reagentItemIds;
    private readonly HashSet<int> _bottleItemIds;
    private readonly int _blazePowderId;

    private BrewingRecipeRegistry(
        ItemPalette palette,
        List<BrewingMixRecipe> mixes,
        List<BrewingContainerRecipe> containers,
        HashSet<int> reagentItemIds,
        HashSet<int> bottleItemIds,
        int blazePowderId)
    {
        _palette = palette;
        _mixes = mixes;
        _containers = containers;
        _reagentItemIds = reagentItemIds;
        _bottleItemIds = bottleItemIds;
        _blazePowderId = blazePowderId;
    }

    public IReadOnlyList<BrewingMixRecipe> Mixes => _mixes;
    public IReadOnlyList<BrewingContainerRecipe> Containers => _containers;

    public static BrewingRecipeRegistry CreateDefault() =>
        CreateDefault(ItemPaletteLoader.FromEmbeddedResource());

    public static BrewingRecipeRegistry CreateDefault(ItemPalette palette)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"Embedded resource '{ResourceName}' not found.");
        return Parse(stream, palette, PotionTable.Default);
    }

    public static BrewingRecipeRegistry Parse(Stream json, ItemPalette palette, PotionTable potions)
    {
        using var doc = JsonDocument.Parse(json);
        var mixes = new List<BrewingMixRecipe>();
        var containers = new List<BrewingContainerRecipe>();
        var reagents = new HashSet<int>();
        var seenMixes = new HashSet<(int Input, short Reagent)>();
        var seenContainers = new HashSet<(short Input, short Reagent)>();

        foreach (var node in doc.RootElement.GetProperty("mixes").EnumerateArray())
        {
            var inputName = node.GetProperty("input").GetString() ?? "";
            var reagentName = node.GetProperty("reagent").GetString() ?? "";
            var outputName = node.GetProperty("output").GetString() ?? "";

            if (!potions.TryFind(inputName, out var inputPotion))
                throw Invalid($"mix references unknown input potion '{inputName}'");
            if (!potions.TryFind(outputName, out var outputPotion))
                throw Invalid($"mix references unknown output potion '{outputName}'");
            if (!palette.TryGet(reagentName, out var reagentId))
                throw Invalid($"mix references unknown reagent item '{reagentName}'");
            if (!seenMixes.Add((inputPotion.Id, reagentId)))
                throw Invalid($"duplicate mix ({inputName} + {reagentName})");

            mixes.Add(new BrewingMixRecipe(inputPotion.Id, reagentName, reagentId, outputPotion.Id));
            reagents.Add(reagentId);
        }

        foreach (var node in doc.RootElement.GetProperty("containers").EnumerateArray())
        {
            var inputName = node.GetProperty("input").GetString() ?? "";
            var reagentName = node.GetProperty("reagent").GetString() ?? "";
            var outputName = node.GetProperty("output").GetString() ?? "";

            if (!palette.TryGet(inputName, out var inputId))
                throw Invalid($"container recipe references unknown input item '{inputName}'");
            if (!palette.TryGet(reagentName, out var reagentId))
                throw Invalid($"container recipe references unknown reagent item '{reagentName}'");
            if (!palette.TryGet(outputName, out var outputId))
                throw Invalid($"container recipe references unknown output item '{outputName}'");
            if (!seenContainers.Add((inputId, reagentId)))
                throw Invalid($"duplicate container recipe ({inputName} + {reagentName})");

            containers.Add(new BrewingContainerRecipe(inputName, inputId, reagentName, reagentId, outputName, outputId));
            reagents.Add(reagentId);
        }

        var bottles = new HashSet<int>
        {
            palette.Require(ItemNames.Potion),
            palette.Require(ItemNames.SplashPotion),
            palette.Require(ItemNames.LingeringPotion),
        };
        foreach (var c in containers)
        {
            bottles.Add(c.InputItemId);
            bottles.Add(c.OutputItemId);
        }

        var blazePowderId = palette.Require(ItemNames.BlazePowder);
        return new BrewingRecipeRegistry(palette, mixes, containers, reagents, bottles, blazePowderId);
    }

    public bool IsFuel(StackId stackId) => stackId.IsItem && stackId.Value == _blazePowderId;

    public bool IsReagent(StackId stackId) => stackId.IsItem && _reagentItemIds.Contains(stackId.Value);

    public bool IsBottle(StackId stackId) => stackId.IsItem && _bottleItemIds.Contains(stackId.Value);

    /// <summary>
    /// Evaluates whether <paramref name="bottle"/> (one potion/splash/lingering bottle) reacts with <paramref name="reagent"/>,
    /// returning the transformed single-bottle slot without mutating inputs.
    /// </summary>
    public bool TryBrew(InventorySlot bottle, InventorySlot reagent, out InventorySlot output)
    {
        output = InventorySlot.Empty;
        if (bottle.IsEmpty || bottle.Count != 1 || reagent.IsEmpty || !reagent.Id.IsItem)
            return false;
        if (!PotionItems.TryResolveBottle(_palette, bottle.Id, out _, out var currentPotion))
            return false;

        foreach (var c in _containers)
        {
            if (bottle.Id.Value == c.InputItemId && reagent.Id.Value == c.ReagentItemId)
            {
                output = new InventorySlot(StackId.FromItem(c.OutputItemId, currentPotion.Id), 1);
                return true;
            }
        }

        foreach (var m in _mixes)
        {
            if (currentPotion.Id == m.InputPotionId && reagent.Id.Value == m.ReagentItemId)
            {
                output = new InventorySlot(StackId.FromItem(bottle.Id.Value, m.OutputPotionId), 1);
                return true;
            }
        }

        return false;
    }

    private static InvalidDataException Invalid(string reason) =>
        new($"{ResourceName}: {reason}.");
}
