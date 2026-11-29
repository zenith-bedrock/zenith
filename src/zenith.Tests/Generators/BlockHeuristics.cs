namespace Zenith.World;

/// <summary>
/// Name-based knowledge the palette cannot express: which blocks need behaviour Zenith does not simulate yet
/// (so they stay unsupported) and which are ground decoration. Everything is matched on the flattened Bedrock block
/// name, so a new vanilla variant (another wood, another flower) is covered without an edit.
/// </summary>
static class BlockSupportRules
{
    // Block entities, liquids, portals and technical blocks: placing them without their logic would be a silent lie.
    private static readonly HashSet<string> ExcludedNames = new(StringComparer.Ordinal)
    {
        "minecraft:air", "minecraft:water", "minecraft:flowing_water", "minecraft:lava", "minecraft:flowing_lava",
        "minecraft:fire", "minecraft:soul_fire", "minecraft:portal", "minecraft:end_portal", "minecraft:end_gateway",
        "minecraft:mob_spawner", "minecraft:trial_spawner", "minecraft:vault", "minecraft:structure_block",
        "minecraft:structure_void", "minecraft:jigsaw", "minecraft:barrier", "minecraft:border_block", "minecraft:allow",
        "minecraft:deny", "minecraft:light_block", "minecraft:beacon", "minecraft:enchanting_table", "minecraft:jukebox",
        "minecraft:conduit", "minecraft:bell", "minecraft:brewing_stand", "minecraft:hopper", "minecraft:lectern",
        "minecraft:unknown", "minecraft:moving_block", "minecraft:info_update", "minecraft:info_update2",
        "minecraft:reserved6", "minecraft:chest", "minecraft:trapped_chest", "minecraft:ender_chest",
        "minecraft:crafting_table", "minecraft:bed", "minecraft:sea_pickle", "minecraft:cake", "minecraft:sponge"
    };

    public static bool IsExcluded(string name)
    {
        if (ExcludedNames.Contains(name)) return true;
        return name.Contains("command_block", StringComparison.Ordinal) ||
               name.Contains("shulker_box", StringComparison.Ordinal) ||
               name.Contains("_sign", StringComparison.Ordinal) ||
               name.Contains("_head", StringComparison.Ordinal) ||
               name.Contains("_skull", StringComparison.Ordinal) ||
               name.EndsWith("_bed", StringComparison.Ordinal) ||
               name.EndsWith("banner", StringComparison.Ordinal) ||
               name.StartsWith("minecraft:item.", StringComparison.Ordinal);
    }

    private static readonly string[] PlantTokens =
    [
        "dandelion", "poppy", "blue_orchid", "allium", "azure_bluet", "_tulip", "oxeye_daisy", "cornflower",
        "lily_of_the_valley", "wither_rose", "torchflower", "closed_eyeblossom", "open_eyeblossom", "short_grass",
        "short_dry_grass", "tall_dry_grass", "fern", "dead_bush", "brown_mushroom", "red_mushroom", "_sapling",
        "crimson_fungus", "warped_fungus", "crimson_roots", "warped_roots", "nether_sprouts", "firefly_bush", "bush"
    ];

    public static bool IsPlant(string name)
    {
        // Block-form mushrooms, leaves and large ferns are not ground decoration.
        if (name.Contains("mushroom_block", StringComparison.Ordinal) || name.Contains("leaves", StringComparison.Ordinal) ||
            name.Contains("large_fern", StringComparison.Ordinal) || name.Contains("sweet_berry", StringComparison.Ordinal))
            return false;
        foreach (var token in PlantTokens)
            if (name.Contains(token, StringComparison.Ordinal)) return true;
        return false;
    }

    /// <summary>Plants that only survive on soil; mushrooms, fungi and roots accept any solid ground.</summary>
    public static bool NeedsSoil(string name) =>
        !(name.Contains("mushroom", StringComparison.Ordinal) || name.Contains("fungus", StringComparison.Ordinal) ||
          name.Contains("roots", StringComparison.Ordinal) || name.Contains("sprouts", StringComparison.Ordinal));

    public static bool IsSoil(string name) =>
        name is "minecraft:grass_block" or "minecraft:dirt" or "minecraft:podzol" or "minecraft:coarse_dirt" or
            "minecraft:rooted_dirt" or "minecraft:mycelium" or "minecraft:moss_block" or "minecraft:mud" or
            "minecraft:farmland" or "minecraft:muddy_mangrove_roots" or "minecraft:dirt_with_roots" or "minecraft:grass_path" or
            "minecraft:dirt_path";

    public static bool IsTorch(string name) =>
        name is "minecraft:torch" or "minecraft:soul_torch" or "minecraft:copper_torch";

    /// <summary>
    /// States that only change appearance (pane connections, leaf bookkeeping bits): the default permutation is placed.
    /// </summary>
    public static bool IsCosmeticState(BlockFamily family)
    {
        foreach (var property in family.Properties)
        {
            if (!(property.Name.StartsWith("minecraft:connection_", StringComparison.Ordinal) ||
                  property.Name is "persistent_bit" or "update_bit" or "deprecated"))
                return false;
        }
        return true;
    }

    /// <summary>State-independent facts about a block type, decided once when the catalog is built (needs the kind already set).</summary>
    public static BlockTraits TraitsOf(BlockFamily family)
    {
        var name = family.Name;
        var traits = BlockTraits.None;
        if (IsSoil(name)) traits |= BlockTraits.Soil;
        if (family.Kind == BlockKind.Plant && NeedsSoil(name)) traits |= BlockTraits.NeedsSoil;
        if (name.StartsWith("minecraft:iron_", StringComparison.Ordinal)) traits |= BlockTraits.RedstoneOnly;
        // Walls, fences and panes join full opaque blocks, not glass or foliage.
        if (family.Kind is BlockKind.Cube or BlockKind.Pillar &&
            !name.Contains("glass", StringComparison.Ordinal) && !name.Contains("leaves", StringComparison.Ordinal))
            traits |= BlockTraits.WallConnectable;
        return traits;
    }
}

/// <summary>Name suffixes that tell block families of the same state signature apart.</summary>
static class BlockNames
{
    public static bool IsDoor(string name) => name.EndsWith("_door", StringComparison.Ordinal);

    public static bool IsTrapdoor(string name) => name.EndsWith("trapdoor", StringComparison.Ordinal);

    public static bool IsFenceGate(string name) => name.EndsWith("fence_gate", StringComparison.Ordinal);

    public static bool IsSlab(string name) => name.EndsWith("_slab", StringComparison.Ordinal);

    public static bool IsDoubleSlab(string name) => name.EndsWith("_double_slab", StringComparison.Ordinal);
}

/// <summary>Name-driven exceptions to "a broken block drops itself", matched on flattened Bedrock names.</summary>
static class BlockDropRules
{
    public static bool TryRedirect(string name, out string redirect, out int count)
    {
        redirect = "";
        count = 1;
        switch (name)
        {
            case "minecraft:stone": redirect = "minecraft:cobblestone"; return true;
            case "minecraft:deepslate": redirect = "minecraft:cobbled_deepslate"; return true;
            case "minecraft:grass_block":
            case "minecraft:podzol":
            case "minecraft:mycelium":
            case "minecraft:farmland":
            case "minecraft:grass_path":
            case "minecraft:dirt_path":
                redirect = "minecraft:dirt";
                return true;
            case "minecraft:short_grass":
            case "minecraft:fern":
            case "minecraft:dead_bush":
                count = 0;
                return true;
        }

        if (name.Contains("glass", StringComparison.Ordinal) && !name.Contains("glazed", StringComparison.Ordinal) ||
            name.Contains("leaves", StringComparison.Ordinal) ||
            name == "minecraft:ice")
        {
            count = 0;
            return true;
        }

        if (name.EndsWith("_double_slab", StringComparison.Ordinal))
        {
            redirect = name[..^"_double_slab".Length] + "_slab";
            count = 2;
            return true;
        }

        return false;
    }
}
