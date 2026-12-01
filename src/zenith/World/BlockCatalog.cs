using System.Collections.Frozen;

namespace Zenith.World;

/// <summary>
/// How a block is placed (which block-state properties the server must decide) and whether Zenith supports it at all.
/// <see cref="Unsupported"/> blocks have behaviour the server cannot yet honour (containers, redstone, liquids…),
/// so they are neither placeable nor breakable by the derived rules; curated entries can still opt in explicitly.
/// Each kind has one <see cref="BlockShape"/> that owns its rules.
/// </summary>
enum BlockKind : byte
{
    Unsupported = 0,

    /// <summary>No server-decided state — placed exactly as held (cubes, glass, panes, fences, leaves, ores…).</summary>
    Cube,

    /// <summary>Axis from the clicked face (logs, pillars, chains).</summary>
    Pillar,

    /// <summary>Facing from yaw, upside-down from face / cursor height.</summary>
    Stairs,

    /// <summary>Half from face / cursor height; merges into a double slab on the matching half.</summary>
    Slab,

    /// <summary>Two slabs in one cell — only ever produced by merging, never placed from an item.</summary>
    DoubleSlab,

    /// <summary>Ground decoration: not solid, needs support underneath and breaks instantly.</summary>
    Plant,

    /// <summary>Facing from the clicked face; needs the block it hangs on.</summary>
    Torch,

    /// <summary>Two-block door: lower half placed, upper half added with it; right click toggles both.</summary>
    Door,

    /// <summary>Facing from yaw, half from face/cursor height; right click toggles.</summary>
    Trapdoor,

    /// <summary>Facing from yaw; right click toggles.</summary>
    FenceGate,

    /// <summary>Connection types and post recomputed from neighbours on every placement or removal next to it.</summary>
    Wall,

    /// <summary>Leaves: placed by a player they are persistent (never decay); grown by world-gen they are not.</summary>
    Leaves,

    /// <summary>Tilled soil with moisture 0..7; reverts to dirt when covered by a solid block.</summary>
    Farmland,

    /// <summary>Cultivated crop (wheat): growth 0..7, passable, stands only on farmland.</summary>
    Crop,

    /// <summary>Snow cover (height 0..7); needs solid non-ice ground underneath and is passable at 1 layer.</summary>
    SnowLayer,

    /// <summary>Its front faces the player who placed it (cardinal direction from the yaw): furnaces, blast furnaces, smokers.</summary>
    Facing,

    /// <summary>A nether portal block: stands only while its frame does (ADR §303).</summary>
    NetherPortal,

    /// <summary>A rail (ADR §404): stands on a solid block, passable, and joins the rails beside it when placed.</summary>
    Rail,

    /// <summary>Redstone dust (ADR §407): stands on a solid block, passable; its signal is the circuit's.</summary>
    Wire,

    /// <summary>A lever or a button (ADR §407): mounted on the face of a solid block, passable, toggled or pressed by a click.</summary>
    Attached
}

/// <summary>
/// Name- and state-driven block knowledge built once from the palette's full state model plus the imported physical
/// properties. A block is placeable/breakable because of what it <i>is</i> (its state signature and material), with
/// hand-curated profiles still taking precedence where they exist. Everything is decided when the catalog is built, so
/// the runtime queries are lookups: no locks, no string work.
/// </summary>
sealed class BlockCatalog
{
    private readonly FrozenDictionary<string, BlockProperty> _properties;

    /// <summary>Blocks whose top face changes walking speed; every other family is <see cref="BlockSurface.Normal"/>.</summary>
    private static readonly FrozenDictionary<string, BlockSurface> Surfaces = new Dictionary<string, BlockSurface>(StringComparer.Ordinal)
    {
        ["minecraft:blue_ice"] = BlockSurface.BlueIce,
        ["minecraft:ice"] = BlockSurface.Ice,
        ["minecraft:packed_ice"] = BlockSurface.Ice,
        ["minecraft:frosted_ice"] = BlockSurface.Ice,
        ["minecraft:soul_sand"] = BlockSurface.SoulSand,
    }.ToFrozenDictionary(StringComparer.Ordinal);

    public BlockCatalog(
        BlockPalette palette,
        FrozenDictionary<string, BlockProperty> properties,
        FrozenDictionary<string, BlockDefinition> definitions,
        FrozenDictionary<string, BlockFact> facts)
    {
        Palette = palette;
        _properties = properties;
        States = BlockStateTable.Build(palette);

        var problems = new List<string>();
        foreach (var family in States.Families)
        {
            family.Surface = Surfaces.GetValueOrDefault(family.Name, BlockSurface.Normal);
            var fact = facts.TryGetValue(family.Name, out var reported) ? reported : (BlockFact?)null;
            family.Falls = fact?.Falls ?? false;
            family.Water = fact?.Water ?? WaterContact.None;
            family.Dig = DeriveDig(family, fact);
            if (properties.TryGetValue(family.Name, out var property))
            {
                family.BlastResistance = property.BlastResistance;
                family.Brightness = property.Brightness;
                family.Flammability = property.Flammability;
                family.FlameEncouragement = property.FlameEncouragement;
            }

            // A block the definitions do not list stays Unsupported: neither placeable nor breakable.
            if (!definitions.TryGetValue(family.Name, out var definition)) continue;
            family.Definition = definition;
            family.Kind = definition.Kind;
            family.Traits = definition.Traits;
            Validate(family, definition, problems);
        }

        if (problems.Count > 0)
            throw new InvalidOperationException(
                $"block_definitions.json does not match the palette ({problems.Count} problems): " +
                string.Join("; ", problems.Take(12)));
    }

    /// <summary>Definitions are data, so a kind that the block cannot honour is caught here, loudly, rather than at placement.</summary>
    private void Validate(BlockFamily family, BlockDefinition definition, List<string> problems)
    {
        foreach (var key in BlockShapes.ForKind(definition.Kind).RequiredKeys)
            if (!family.Has(key))
                problems.Add($"{family.Name} is {definition.Kind} but has no '{key.Name}'");

        if (definition.MergesInto is { } merged)
        {
            if (States.TryGetFamily(merged, out var target)) family.DoubleSlab = target;
            else problems.Add($"{family.Name} merges into unknown block '{merged}'");
        }
        else if (definition.Kind == BlockKind.Slab)
        {
            problems.Add($"{family.Name} is a slab without 'mergesInto'");
        }
    }

    public BlockPalette Palette { get; }

    /// <summary>Typed state access by runtime id.</summary>
    public BlockStateTable States { get; }

    public bool TryGetProperty(string name, out BlockProperty property) => _properties.TryGetValue(name, out property);

    public BlockKind KindOf(string name) =>
        States.TryGetFamily(name, out var family) ? family.Kind : BlockKind.Unsupported;

    public BlockKind KindOf(int runtimeId) => States.FamilyOf(runtimeId)?.Kind ?? BlockKind.Unsupported;

    public bool IsPlaceable(int runtimeId) =>
        KindOf(runtimeId) is not (BlockKind.Unsupported or BlockKind.DoubleSlab);

    /// <summary>Blocks that must not obstruct movement or placement checks (flowers, grass, crops, torches, thin snow, open doors/gates/trapdoors).</summary>
    public bool IsPassable(int runtimeId)
    {
        var kind = KindOf(runtimeId);
        if (kind is BlockKind.Plant or BlockKind.Crop or BlockKind.Torch or BlockKind.Rail or BlockKind.Wire or BlockKind.Attached) return true;
        if (kind == BlockKind.SnowLayer) return States.Int(runtimeId, StateKeys.SnowHeight) == 0;
        return kind is BlockKind.Door or BlockKind.Trapdoor or BlockKind.FenceGate && States.Bit(runtimeId, StateKeys.Open);
    }

    /// <summary>How the block digs, derived from its hardness and the BDS facts; false for unbreakable ones. Not a permission to dig it.</summary>
    public bool TryGetDigProfile(int runtimeId, out DigProfile profile)
    {
        profile = default;
        if (States.FamilyOf(runtimeId)?.Dig is not { } derived) return false;
        profile = derived;
        return true;
    }

    /// <summary>
    /// Hardness from <c>block_properties.json</c>; effective tools, harvest rule and minimum level from what BDS reported (ADR §186).
    /// A block BDS could not roll loot for, or that the properties do not list or mark unbreakable, has no profile. Whether survival may
    /// dig a block at all is <see cref="Blocks.TryGetDigProfile"/>'s decision (supported by a definition, or handled in code).
    /// </summary>
    private DigProfile? DeriveDig(BlockFamily family, BlockFact? fact)
    {
        if (!_properties.TryGetValue(family.Name, out var property) || property.IsUnbreakable) return null;
        if (fact is not { LootWith: not null } reported) return null;

        var (harvest, tools) = reported.HarvestRule();
        return new DigProfile(property.Hardness, reported.EffectiveTools, harvest, tools, reported.MinHarvestLevel);
    }
}
