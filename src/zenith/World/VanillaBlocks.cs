using System.Collections.Frozen;
using System.Text.Json;

namespace Zenith.World;

/// <summary>
/// What a stock BDS reports about one block type (ADR §186): its tags, the sampled tools whose loot was not empty
/// (<see cref="LootWith"/>, "hand" for the bare hand; null when BDS could not roll its loot), and whether it falls.
/// </summary>
readonly record struct BlockFact(FrozenSet<string> Tags, FrozenSet<string>? LootWith, bool Falls, WaterContact Water = WaterContact.None)
{
    public const string Hand = "hand";

    /// <summary>The tools that dig this block faster, from its <c>minecraft:is_*_item_destructible</c> tags.</summary>
    public ToolKind EffectiveTools
    {
        get
        {
            var kinds = ToolKind.None;
            foreach (var (kind, tag) in ToolKinds.DestructibleTags)
                if (Tags.Contains(tag)) kinds |= kind;
            return kinds;
        }
    }

    /// <summary>The lowest harvest level that gets the block's loot, from its <c>minecraft:*_tier_destructible</c> tag (0 when it has none).</summary>
    public int MinHarvestLevel
    {
        get
        {
            var level = 0;
            foreach (var (tier, tag) in ToolKinds.TierDestructibleTags)
                if (Tags.Contains(tag)) level = Math.Max(level, tier.HarvestLevel());
            return level;
        }
    }

    /// <summary>
    /// Which tools the block's loot needs: <see cref="Harvest.Any"/> when the bare hand gets loot, <see cref="Harvest.Never"/> when no
    /// sampled tool does (glass, budding amethyst), otherwise the kinds whose tool got loot (the best tool of each kind was sampled).
    /// </summary>
    public (Harvest Rule, ToolKind Tools) HarvestRule()
    {
        if (LootWith is not { } loot) throw new InvalidOperationException("BDS could not roll this block's loot.");
        if (loot.Contains(Hand)) return (Harvest.Any, ToolKind.None);
        var tools = ToolKind.None;
        foreach (var (kind, sample) in ToolKinds.SampledTools)
            if (loot.Contains(sample)) tools |= kind;
        return tools == ToolKind.None ? (Harvest.Never, ToolKind.None) : (Harvest.Tools, tools);
    }
}

/// <summary>How a block meets water, as BDS answers for its default state (ADR §189).</summary>
[Flags]
enum WaterContact : byte
{
    None = 0,

    /// <summary>It can hold water in its liquid layer (waterlogging).</summary>
    Holds = 1,

    /// <summary>Flowing water destroys it, dropping nothing.</summary>
    Breaks = 2,

    /// <summary>It stops flowing water.</summary>
    Blocks = 4,

    /// <summary>Flowing water into it spawns its loot (a torch, a flower).</summary>
    Drops = 8
}

enum Harvest : byte
{
    /// <summary>Any tool, or none, gets the loot.</summary>
    Any,

    /// <summary>Only the listed tool kinds, at the block's minimum harvest level, get the loot.</summary>
    Tools,

    /// <summary>Breaking it never yields its loot in survival.</summary>
    Never
}

/// <summary>The block facts of <c>data/vanilla_blocks.json</c>, read from a stock BDS by <c>bedrock-data vanilla-dump</c> (ADR §186).</summary>
static class VanillaBlocks
{
    public const string ResourceName = "vanilla_blocks.json";

    public static FrozenDictionary<string, BlockFact> LoadEmbedded(System.Reflection.Assembly? assembly = null)
    {
        assembly ??= typeof(VanillaBlocks).Assembly;
        using var stream = assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"Embedded resource '{ResourceName}' not found.");
        return FromJsonStream(stream);
    }

    public static FrozenDictionary<string, BlockFact> FromJsonStream(Stream stream)
    {
        using var doc = JsonDocument.Parse(stream);
        if (!doc.RootElement.TryGetProperty("blocks", out var blocks) || blocks.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException($"{ResourceName} missing object 'blocks'.");

        var map = new Dictionary<string, BlockFact>(StringComparer.Ordinal);
        foreach (var block in blocks.EnumerateObject())
        {
            var row = block.Value;
            var tags = row.TryGetProperty("tags", out var t) ? Set(t) : FrozenSet<string>.Empty;
            var lootWith = row.TryGetProperty("loot_with", out var l) ? Set(l) : null;
            if (lootWith is null && !(row.TryGetProperty("loot_error", out var e) && e.GetBoolean()))
                throw new InvalidOperationException($"{ResourceName}: '{block.Name}' has neither loot_with nor loot_error.");
            map.Add(block.Name, new BlockFact(tags, lootWith, row.TryGetProperty("falls", out var f) && f.GetBoolean(), WaterOf(block.Name, row)));
        }
        return map.ToFrozenDictionary(StringComparer.Ordinal);
    }

    private static WaterContact WaterOf(string name, JsonElement row)
    {
        if (!row.TryGetProperty("water", out var water)) return WaterContact.None;
        var contact = WaterContact.None;
        foreach (var flag in water.EnumerateArray())
            contact |= flag.GetString() switch
            {
                "holds" => WaterContact.Holds,
                "breaks" => WaterContact.Breaks,
                "blocks" => WaterContact.Blocks,
                "drops" => WaterContact.Drops,
                var other => throw new InvalidOperationException($"{ResourceName}: '{name}' has unknown water flag '{other}'.")
            };
        return contact;
    }

    private static FrozenSet<string> Set(JsonElement array) =>
        array.EnumerateArray().Select(e => e.GetString()!).ToFrozenSet(StringComparer.Ordinal);
}
