using System.Diagnostics.CodeAnalysis;
using Zenith.Gameplay.Survival;
using Zenith.Player;
using Zenith.World;

namespace Zenith.Gameplay.Inventory;

/// <summary>
/// Every grid-craftable vanilla recipe (see <see cref="RecipeDataReader"/>) plus the two ways to craft one: from an
/// open crafting grid (<see cref="TryCraftFromGrid"/>) and from a recipe-book request over the grid and the inventory
/// (<see cref="TryPlanAutoCraft"/>). It maps stacks to what <see cref="RecipeMatcher"/> sees; the matching rules live
/// there.
/// </summary>
sealed class RecipeRegistry
{
    public const string EmbeddedLogicalName = "recipes.json.gz";

    private readonly Dictionary<uint, CraftingRecipe> _byNetId = new();
    private readonly Dictionary<string, uint> _byId = new();
    private readonly ItemPalette _palette;

    private RecipeRegistry(ItemPalette palette, IEnumerable<CraftingRecipe> recipes)
    {
        _palette = palette;
        foreach (var recipe in recipes)
        {
            _byNetId[recipe.NetId] = recipe;
            _byId[recipe.Id] = recipe.NetId;
        }
    }

    public static RecipeRegistry CreateDefault() => CreateDefault(ItemPaletteLoader.FromEmbeddedResource());

    public static RecipeRegistry CreateDefault(ItemPalette itemPalette)
    {
        using var stream = typeof(RecipeRegistry).Assembly.GetManifestResourceStream(EmbeddedLogicalName)
            ?? throw new InvalidOperationException($"Embedded resource '{EmbeddedLogicalName}' not found.");
        Blocks.EnsureLoaded();
        var recipes = RecipeDataReader.Read(stream, itemPalette);
        AppendTippedArrowRecipes(recipes, itemPalette);
        return new RecipeRegistry(itemPalette, recipes);
    }

    public static RecipeRegistry FromStream(Stream gzipJson, ItemPalette itemPalette)
    {
        Blocks.EnsureLoaded();
        return new RecipeRegistry(itemPalette, RecipeDataReader.Read(gzipJson, itemPalette));
    }

    public int Count => _byNetId.Count;

    public bool TryGetNetId(string recipeId, out uint netId) => _byId.TryGetValue(recipeId, out netId);

    public uint NetIdOf(string recipeId) =>
        _byId.TryGetValue(recipeId, out var id) ? id : throw new KeyNotFoundException($"Unknown recipe '{recipeId}'.");

    public bool TryGet(uint netId, [NotNullWhen(true)] out CraftingRecipe? recipe) => _byNetId.TryGetValue(netId, out recipe);

    /// <summary>All recipes ordered by net id — the SSOT for the CraftingData wire.</summary>
    public IReadOnlyList<CraftingRecipe> Recipes => _byNetId.Values.OrderBy(r => r.NetId).ToList();

    /// <summary>
    /// Whether <paramref name="grid"/> holds exactly this recipe's ingredients (shape-aware for shaped recipes);
    /// on success <paramref name="used"/> lists the grid cells one craft takes one item from.
    /// </summary>
    public bool TryMatch(CraftingRecipe recipe, ICraftGrid grid, out List<int> used)
    {
        var cells = new GridItem?[grid.GridSize];
        for (var i = 0; i < cells.Length; i++) cells[i] = ItemOf(grid.GetGrid(i));

        used = [];
        return RecipeMatcher.TryMatchGrid(recipe, cells, grid.GridSize == 4 ? 2 : 3, used);
    }

    /// <summary>
    /// Match + consume <paramref name="times"/> crafts from <paramref name="grid"/> (0 is read as 1: the wire's craft
    /// count is boilerplate for a plain craft). A request for more crafts than the grid affords, or than one result
    /// stack can hold, is refused, not reduced: the client's own Consume list was computed for the count it asked for.
    /// The grid is restored if anything fails.
    /// </summary>
    public bool TryCraftFromGrid(ICraftGrid grid, uint netId, out InventorySlot output, int times, bool isAtCraftingTable)
    {
        output = InventorySlot.Empty;
        // This single-result API cannot take custody of secondary results. Refuse before consuming.
        if (!TryGet(netId, out var single) || single.Outputs.Length != 1 ||
            !TryCraftOutputsFromGrid(grid, netId, out var outputs, times, isAtCraftingTable)) return false;
        output = outputs[0];
        return true;
    }

    public bool TryCraftOutputsFromGrid(ICraftGrid grid, uint netId, out InventorySlot[] outputs, int times, bool isAtCraftingTable)
    {
        outputs = [];
        if (times == 0) times = 1;
        if (!TryResolveCraft(netId, times, isAtCraftingTable, out var recipe)) return false;
        if (!TryMatch(recipe, grid, out var used)) return false;

        foreach (var i in used)
            if (grid.GetGrid(i).Count < times) return false;

        var snapshot = grid.CaptureSnapshot();
        foreach (var i in used)
        {
            var slot = grid.GetGrid(i);
            var left = slot.Count - times;
            if (!grid.TrySetGrid(i, left == 0 ? InventorySlot.Empty : slot with { Count = left }))
            {
                grid.RestoreSnapshot(snapshot);
                return false;
            }
        }

        outputs = recipe.Outputs.Select(o => new InventorySlot(o.Stack, o.Count * times)).ToArray();
        return true;
    }

    /// <summary>
    /// Recipe-book crafting: how much of each of <paramref name="sources"/> (the open grid's cells, then the player's
    /// slots, in the order the caller wants them drained) <paramref name="times"/> crafts take; see
    /// <see cref="RecipeMatcher.TryAllocate"/>. Like <see cref="TryCraftFromGrid"/> an unaffordable or over-large
    /// request is refused, never reduced. Nothing is mutated.
    /// </summary>
    public bool TryPlanAutoCraft(
        uint netId,
        int times,
        IReadOnlyList<InventorySlot> sources,
        bool isAtCraftingTable,
        [NotNullWhen(true)] out CraftingRecipe? recipe,
        out int[] takes)
    {
        takes = new int[sources.Count];
        if (!TryResolveCraft(netId, times, isAtCraftingTable, out recipe)) return false;
        var stacks = sources.Select(s => new SourceStack(ItemOf(s), s.Count)).ToArray();
        return RecipeMatcher.TryAllocate(recipe, times, stacks, out takes);
    }

    /// <summary>The checks every craft shares: the recipe exists, fits the open grid, and <paramref name="times"/> results fit one stack.</summary>
    private bool TryResolveCraft(uint netId, int times, bool isAtCraftingTable, [NotNullWhen(true)] out CraftingRecipe? recipe)
    {
        if (!_byNetId.TryGetValue(netId, out recipe) || recipe.Outputs.Length == 0) return false;
        if (recipe.RequiresTable && !isAtCraftingTable) return false;
        if (times <= 0) return false;
        return recipe.Outputs.Length <= PlayerCraftUi.MaxCreatedOutputs &&
            recipe.Outputs.All(o => o.Count > 0 && times <= ItemStackLimits.For(o.Stack) / o.Count);
    }

    /// <summary>Name and aux of whatever sits in a grid cell (blocks and items share the namespace); null when empty.</summary>
    private GridItem? ItemOf(InventorySlot slot)
    {
        if (slot.IsEmpty) return null;
        if (slot.Id.IsBlock) return new GridItem(Blocks.TryGetName(slot.Id.Value, out var b) ? b : "", 0);
        if (!_palette.TryGetName(slot.Id.Value, out var name)) return new GridItem("", 0);
        var aux = slot.Id.Aux == 0 && PotionItems.TryResolveBottle(_palette, slot.Id, out _, out var potion)
            ? potion.Id
            : slot.Id.Aux;
        return new GridItem(name, aux);
    }

    private static void AppendTippedArrowRecipes(List<CraftingRecipe> recipes, ItemPalette palette)
    {
        if (!palette.TryGet(ItemNames.Arrow, out var arrowItemId) || !palette.TryGet(ItemNames.LingeringPotion, out _))
            return;

        var existingIds = recipes.Select(r => r.Id).ToHashSet(StringComparer.Ordinal);
        var nextNetId = recipes.Count == 0 ? 1u : recipes.Max(r => r.NetId) + 1u;
        var plainArrow = (RecipeIngredient?)new RecipeIngredient(ItemNames.Arrow, null, 1, 0);

        foreach (var potion in PotionTable.Default.Definitions.OrderBy(p => p.Id))
        {
            if (potion.Effects.Count == 0 || potion.Id < PotionTable.FirstEffectPotionId)
                continue;

            var recipeId = $"minecraft:tipped_arrow_{potion.Name}";
            if (!existingIds.Add(recipeId))
                continue;

            var lingering = (RecipeIngredient?)new RecipeIngredient(ItemNames.LingeringPotion, null, 1, potion.Id);
            RecipeIngredient?[] cells =
            [
                plainArrow, plainArrow, plainArrow,
                plainArrow, lingering,  plainArrow,
                plainArrow, plainArrow, plainArrow
            ];
            RecipeOutput[] outputs = [new RecipeOutput(StackId.FromItem(arrowItemId, potion.Id + 1), 8)];

            recipes.Add(new CraftingRecipe(
                nextNetId++,
                recipeId,
                Shaped: true,
                Width: 3,
                Height: 3,
                AssumeSymmetry: true,
                Station: "crafting_table",
                Cells: cells,
                Outputs: outputs));
        }
    }
}
