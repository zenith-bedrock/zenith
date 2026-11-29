using System.Collections.Frozen;

namespace Zenith.World;

/// <summary>
/// Digging tool kinds. A tool is one kind; a block's effective and harvest tools are a set (<see cref="BlockFact"/>), hence flags.
/// The names match the BDS tags they come from (<c>minecraft:is_pickaxe</c>, <c>minecraft:is_pickaxe_item_destructible</c>…).
/// </summary>
[Flags]
enum ToolKind : byte
{
    None = 0,
    Pickaxe = 1,
    Axe = 2,
    Shovel = 4,
    Hoe = 8,
    Sword = 16,
    Shears = 32
}

/// <summary>Tool tiers, by the BDS item tag that names them (<c>minecraft:golden_tier</c>…). Order is not harvest order: see <see cref="ToolTiers"/>.</summary>
enum ToolTier : byte
{
    None = 0,
    Wood,
    Gold,
    Stone,
    Copper,
    Iron,
    Diamond,
    Netherite
}

/// <summary>
/// Per-tier game constants, keyed by tier as Dragonfly does (ADR §186). The harvest levels are confirmed by BDS: for every block, its tier
/// tag predicts exactly which pickaxe tiers get its loot (<c>VanillaBlockFactsTests</c>).
/// </summary>
static class ToolTiers
{
    public static int HarvestLevel(this ToolTier tier) => tier switch
    {
        ToolTier.Wood or ToolTier.Gold => 1,
        ToolTier.Stone or ToolTier.Copper => 2,
        ToolTier.Iron => 3,
        ToolTier.Diamond => 4,
        ToolTier.Netherite => 5,
        _ => 0
    };

    /// <summary>Mining speed of a tiered tool on a block it is effective on (bare hand = 1).</summary>
    public static double MiningEfficiency(this ToolTier tier) => tier switch
    {
        ToolTier.Wood => 2,
        ToolTier.Stone => 4,
        ToolTier.Copper => 5,
        ToolTier.Iron => 6,
        ToolTier.Diamond => 8,
        ToolTier.Netherite => 9,
        ToolTier.Gold => 12,
        _ => 1
    };
}

/// <summary>The BDS tag names behind <see cref="ToolKind"/> and <see cref="ToolTier"/>, and the tools the BDS dump sampled.</summary>
static class ToolKinds
{
    public static readonly (ToolKind Kind, string Tag)[] ItemTags =
    [
        (ToolKind.Pickaxe, "minecraft:is_pickaxe"), (ToolKind.Axe, "minecraft:is_axe"), (ToolKind.Shovel, "minecraft:is_shovel"),
        (ToolKind.Hoe, "minecraft:is_hoe"), (ToolKind.Sword, "minecraft:is_sword"), (ToolKind.Shears, "minecraft:is_shears"),
    ];

    public static readonly (ToolTier Tier, string Tag)[] TierTags =
    [
        (ToolTier.Wood, "minecraft:wooden_tier"), (ToolTier.Gold, "minecraft:golden_tier"), (ToolTier.Stone, "minecraft:stone_tier"),
        (ToolTier.Copper, "minecraft:copper_tier"), (ToolTier.Iron, "minecraft:iron_tier"), (ToolTier.Diamond, "minecraft:diamond_tier"),
        (ToolTier.Netherite, "minecraft:netherite_tier"),
    ];

    public static readonly (ToolKind Kind, string Tag)[] DestructibleTags =
    [
        (ToolKind.Pickaxe, "minecraft:is_pickaxe_item_destructible"), (ToolKind.Axe, "minecraft:is_axe_item_destructible"),
        (ToolKind.Shovel, "minecraft:is_shovel_item_destructible"), (ToolKind.Hoe, "minecraft:is_hoe_item_destructible"),
        (ToolKind.Sword, "minecraft:is_sword_item_destructible"), (ToolKind.Shears, "minecraft:is_shears_item_destructible"),
    ];

    public static readonly (ToolTier Tier, string Tag)[] TierDestructibleTags =
    [
        (ToolTier.Stone, "minecraft:stone_tier_destructible"), (ToolTier.Iron, "minecraft:iron_tier_destructible"),
        (ToolTier.Diamond, "minecraft:diamond_tier_destructible"),
    ];

    /// <summary>The best tool of each kind the dump rolled loot with (<c>tools/bedrock-data/bds-dump</c>).</summary>
    public static readonly (ToolKind Kind, string Item)[] SampledTools =
    [
        (ToolKind.Pickaxe, "minecraft:netherite_pickaxe"), (ToolKind.Axe, "minecraft:netherite_axe"), (ToolKind.Shovel, "minecraft:netherite_shovel"),
        (ToolKind.Hoe, "minecraft:netherite_hoe"), (ToolKind.Sword, "minecraft:netherite_sword"), (ToolKind.Shears, "minecraft:shears"),
    ];
}

readonly record struct ToolInfo(ToolKind Kind, ToolTier Tier)
{
    public static ToolInfo None => new(ToolKind.None, ToolTier.None);

    /// <summary>Tierless tools (shears) harvest what a wooden tool does, as in Dragonfly.</summary>
    public int HarvestLevel => Kind == ToolKind.None ? 0 : Math.Max(1, Tier.HarvestLevel());

    /// <summary>
    /// Speed on a block this tool is effective on. Swords are effective only on the block BDS tags for them (cobweb), where vanilla gives
    /// 15; shears use Dragonfly's 1.5 (ADR §186 leaves their per-block speeds out).
    /// </summary>
    public double MiningEfficiency => Kind switch
    {
        ToolKind.None => 1,
        ToolKind.Sword => 15,
        ToolKind.Shears => 1.5,
        _ => Tier.MiningEfficiency()
    };

    public static ToolInfo FromTags(IReadOnlySet<string> tags)
    {
        var kind = ToolKind.None;
        foreach (var (k, tag) in ToolKinds.ItemTags)
            if (tags.Contains(tag)) { kind = k; break; }
        if (kind == ToolKind.None) return None;
        var tier = ToolTier.None;
        foreach (var (t, tag) in ToolKinds.TierTags)
            if (tags.Contains(tag)) { tier = t; break; }
        return new ToolInfo(kind, tier);
    }
}

/// <summary>
/// The digging tool each item network id is, read from the BDS item tags (ADR §186). Built once per item palette by
/// <c>ServerResources.Load</c>; a read before that throws instead of indexing another palette.
/// </summary>
static class Tools
{
    private static volatile FrozenDictionary<int, ToolInfo>? _byNetworkId;

    public static void Load(ItemPalette palette, VanillaItems items)
    {
        ArgumentNullException.ThrowIfNull(palette);
        ArgumentNullException.ThrowIfNull(items);
        var map = new Dictionary<int, ToolInfo>();
        foreach (var entry in palette.Entries)
        {
            var tool = items.ToolOf(entry.Name);
            if (tool.Kind != ToolKind.None) map.Add(entry.NetworkId, tool);
        }
        _byNetworkId = map.ToFrozenDictionary();
    }

    private static FrozenDictionary<int, ToolInfo> Current => _byNetworkId
        ?? throw new InvalidOperationException("The tool table is not loaded: ServerResources.Load builds it (a test calls Tools.Load).");

    public static bool TryAsTool(int stackTypeId, out ToolInfo tool)
    {
        if (Current.TryGetValue(stackTypeId, out tool)) return true;
        tool = ToolInfo.None;
        return false;
    }

    public static ToolInfo AsTool(int stackTypeId) => TryAsTool(stackTypeId, out var tool) ? tool : ToolInfo.None;

    public static bool IsTool(int stackTypeId) => TryAsTool(stackTypeId, out _);

    public static bool IsHoe(StackId stack) =>
        stack.IsItem && TryAsTool(stack.Value, out var tool) && tool.Kind == ToolKind.Hoe;

    public static bool IsShovel(StackId stack) =>
        stack.IsItem && TryAsTool(stack.Value, out var tool) && (tool.Kind & ToolKind.Shovel) != 0;
}
