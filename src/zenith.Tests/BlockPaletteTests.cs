using Xunit;
using Zenith.Nbt;
using Zenith.World;

namespace Zenith.Tests;

public class BlockPaletteTests
{
    // Hashes historically hardcoded in Blocks.cs — must match palette network_id.
    private const int ExpectedAir = unchecked((int)0xDBF44120); // -604749536
    private const int ExpectedStone = unchecked((int)0x80310E21); // -2144268767
    private const int ExpectedGrass = unchecked((int)0xDE3128B4); // -567203660

    [Fact]
    public void Protocol_2225_palette_keeps_unchanged_states_and_has_the_new_ones()
    {
        var palette = BlockPaletteLoader.FromEmbeddedResource();
        Assert.Equal(23960, palette.ReverseCount);
        Assert.Equal(764450303, palette.Require("minecraft:blue_stained_glass_pane"));
        Assert.Equal(-1029516991, palette.Require("minecraft:stone_stairs"));
        Assert.Equal(1948266517, palette.Require("minecraft:red_concrete_slab"));
    }

    /// <summary>
    /// Hashes a stock BDS 1.26.63.1 sent for blocks placed in a test world (UpdateBlock, recorded 2026-11-29, ADR §185): redstone
    /// wire in five connection shapes, fire and chorus plant. None of them existed in the 1.26.52 palette.
    /// </summary>
    [Theory]
    [InlineData(1399972871, "minecraft:redstone_wire")]
    [InlineData(-161133073, "minecraft:redstone_wire")]
    [InlineData(710706914, "minecraft:redstone_wire")]
    [InlineData(-213468919, "minecraft:redstone_wire")]
    [InlineData(-1023367803, "minecraft:redstone_wire")]
    [InlineData(-277486115, "minecraft:fire")]
    [InlineData(608930726, "minecraft:chorus_plant")]
    public void Every_state_hash_a_2225_bds_sent_is_in_the_palette(int hash, string name)
    {
        var palette = BlockPaletteLoader.FromEmbeddedResource();
        Assert.True(palette.TryGetName(hash, out var found), $"hash {hash} is not in the palette");
        Assert.Equal(name, found);
    }

    /// <summary>Every network id in the palette is the client's hash of its state: FNV-1a 32 over LE NBT {name, states (keys sorted)}.</summary>
    [Fact]
    public void Every_palette_network_id_is_the_fnv_hash_of_its_state()
    {
        var raw = new MemoryStream();
        using (var file = File.OpenRead(RepoPaths.Source("data", "block_palette.nbt")))
        using (var gz = new System.IO.Compression.GZipStream(file, System.IO.Compression.CompressionMode.Decompress))
            gz.CopyTo(raw);
        var root = Zenith.Nbt.NbtCodec.Decode(raw.ToArray(), Zenith.Nbt.NbtEncoding.BigEndian).Root.Tag.AsCompound();
        var wrong = new List<string>();
        foreach (var tag in root["blocks"].AsList().Items)
        {
            var entry = tag.AsCompound();
            var states = entry.TryGetCompound("states", out var s) ? s : new Zenith.Nbt.NbtCompound();
            var sorted = new Zenith.Nbt.NbtCompound();
            foreach (var (key, value) in states.Entries.OrderBy(e => e.Key, StringComparer.Ordinal)) sorted.Set(key, value);
            var bytes = Zenith.Nbt.NbtCodec.Encode(new Zenith.Nbt.NbtNamedTag("", Zenith.Nbt.NbtTag.Compound(
                new Zenith.Nbt.NbtCompound().SetString("name", entry["name"].AsString()).SetCompound("states", sorted))),
                Zenith.Nbt.NbtEncoding.LittleEndian);
            var hash = 0x811c9dc5u;
            foreach (var b in bytes) hash = (hash ^ b) * 0x01000193u;
            // minecraft:unknown is the one special case: the client gives it a fixed id instead of its hash (Falcon's
            // BlockStateHasher special-cases it too).
            if (unchecked((int)hash) != entry["network_id"].AsInt() && entry["name"].AsString() != "minecraft:unknown")
                wrong.Add(entry["name"].AsString());
        }
        Assert.Empty(wrong);
    }

    [Fact]
    public void Block_palette_file_resolves_air_stone_grass_network_ids()
    {
        var path = RepoPaths.Source("data", "block_palette.nbt");
        Assert.True(File.Exists(path), $"Missing palette at {path}");
        var palette = BlockPaletteLoader.FromGzipFile(path);
        Assert.Equal(ExpectedAir, palette.Require("minecraft:air"));
        Assert.Equal(ExpectedStone, palette.Require("minecraft:stone"));
        Assert.Equal(ExpectedGrass, palette.Require("minecraft:grass_block"));
    }

    [Fact]
    public void Blocks_Load_from_embedded_matches_expected_hashes()
    {
        // The embedded palette is what the process runs on. Not reloaded here: swapping the process-wide tables under other tests
        // that run at the same time was the cause of an intermittent random-tick failure (plan 002, phase 4a).
        Blocks.EnsureLoaded();
        var palette = BlockPaletteLoader.FromEmbeddedResource();
        Assert.Equal(ExpectedAir, palette.Require("minecraft:air"));
        Assert.Equal(ExpectedAir, Blocks.Air);
        Assert.Equal(ExpectedStone, Blocks.Stone);
        Assert.Equal(ExpectedGrass, Blocks.GrassBlock);
    }

    [Fact]
    public void Chest_Require_name_is_south_and_cardinals_resolve()
    {
        var palette = BlockPaletteLoader.FromEmbeddedResource();
        Blocks.EnsureLoaded();

        const int south = 741882976;
        const int west = 1429214429;
        const int north = -1132117234;
        const int east = 2001328343;

        Assert.Equal(south, palette.Require("minecraft:chest"));
        Assert.Equal(south, Blocks.Chest);
        Assert.Equal(south, palette.Require("minecraft:chest", Blocks.CardinalDirectionKey, Blocks.CardinalSouth));
        Assert.Equal(west, palette.Require("minecraft:chest", Blocks.CardinalDirectionKey, Blocks.CardinalWest));
        Assert.Equal(north, palette.Require("minecraft:chest", Blocks.CardinalDirectionKey, Blocks.CardinalNorth));
        Assert.Equal(east, palette.Require("minecraft:chest", Blocks.CardinalDirectionKey, Blocks.CardinalEast));

        Assert.True(Blocks.IsChest(south));
        Assert.True(Blocks.IsChest(west));
        Assert.True(Blocks.IsChest(north));
        Assert.True(Blocks.IsChest(east));
        Assert.False(Blocks.IsChest(Blocks.Stone));
        Assert.Equal(75, Blocks.BreakTicks(north));
        Assert.Equal(north, Blocks.ChestForFacing(Blocks.CardinalNorth));
    }

    [Fact]
    public void Reverse_map_covers_dump_entries_outside_curated_facade()
    {
        var palette = BlockPaletteLoader.FromEmbeddedResource();
        Blocks.EnsureLoaded();

        Assert.True(palette.ReverseCount > palette.Count,
            "reverse map must include state variants beyond preferred-per-name");

        // Cobblestone is in the dump but not a Blocks.* const — must still resolve for wire bridge.
        Assert.True(palette.TryGet("minecraft:cobblestone", out var cobbleRid));
        Assert.NotEqual(Blocks.Stone, cobbleRid);
        Assert.True(palette.TryGetName(cobbleRid, out var fromPalette));
        Assert.Equal("minecraft:cobblestone", fromPalette);
        Assert.True(Blocks.TryGetName(cobbleRid, out var fromBlocks));
        Assert.Equal("minecraft:cobblestone", fromBlocks);

        var items = ItemPaletteLoader.FromEmbeddedResource();
        Assert.True(items.TryGet("minecraft:cobblestone", out var cobbleItem));
        Assert.NotEqual(items.Require("minecraft:air"), cobbleItem);
        Assert.NotEqual(0, cobbleItem);
    }

    [Fact]
    public void IsPlaceable_allowlists_starter_set_not_arbitrary_palette_rids()
    {
        var palette = BlockPaletteLoader.FromEmbeddedResource();
        Blocks.EnsureLoaded();

        Assert.True(Blocks.IsPlaceable(Blocks.Stone));
        Assert.True(Blocks.IsPlaceable(Blocks.Cobblestone));
        Assert.True(Blocks.IsPlaceable(Blocks.OakLeaves));
        Assert.True(Blocks.IsPlaceable(Blocks.Chest));
        Assert.True(Blocks.IsPlaceable(Blocks.ChestForFacing(Blocks.CardinalNorth)));
        Assert.False(Blocks.IsPlaceable(Blocks.Air));
        Assert.False(Blocks.IsPlaceable(Blocks.Water));
        Assert.True(palette.TryGet("minecraft:furnace", out var unsupportedRid));
        Assert.False(Blocks.IsPlaceable(unsupportedRid));
        Assert.True(Blocks.IsPlaceable(palette.Require("minecraft:gold_block")), "full cubes are placeable through the catalog");
        Assert.False(Blocks.IsPlaceable(int.MaxValue));
    }

    [Fact]
    public void PropertyData_empty_compound_is_valid_network_nbt()
    {
        var bytes = NbtCodec.Encode(
            new NbtNamedTag("", NbtTag.Compound(new NbtCompound())),
            NbtEncoding.Network);
        Assert.Equal(new byte[] { 0x0A, 0x00, 0x00 }, bytes);
        var decoded = NbtCodec.Decode(bytes, NbtEncoding.Network);
        Assert.Equal("", decoded.Root.Name);
        Assert.Equal(0, decoded.Root.Tag.AsCompound().Count);
    }
}
