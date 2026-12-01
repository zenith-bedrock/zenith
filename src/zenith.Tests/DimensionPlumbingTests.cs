using Xunit;
using Zenith.Gameplay.Runtime;
using Zenith.Gameplay.WorldInteraction;
using Zenith.Session;
using Zenith.World;

namespace Zenith.Tests;

/// <summary>ADR §301: the level holds a world per dimension, each with its own height, and the world's systems run per dimension.</summary>
public sealed class DimensionPlumbingTests
{
    /// <summary>A Nether-high column of netherrack under y 10, enough to tell the dimensions apart.</summary>
    private sealed class TestNetherTerrain : ITerrainProvider
    {
        public TerrainColumn GetBaseColumn(int chunkX, int chunkZ)
        {
            var column = new GeneratedColumn(DimensionHeight.Nether);
            for (var x = 0; x < 16; x++)
            for (var z = 0; z < 16; z++)
            for (var y = 0; y < 10; y++)
                column.Set(x, y, z, Blocks.Bedrock);
            return column.Build(8);
        }

        public int SampleBaseBlock(int x, int y, int z) => y is >= 0 and < 10 ? Blocks.Bedrock : Blocks.Air;
        public int SampleSpawnFeetY(int x, int z) => 10;
    }

    private sealed class RecordingSystem : IGameSystem
    {
        public List<Player.Player> Seen { get; } = [];
        public void Tick(GameClock clock, IReadOnlyList<Player.Player> online) => Seen.AddRange(online);
    }

    [Fact]
    public void The_three_heights_are_BDS_ranges()
    {
        Assert.Equal((-64, 319, 24), (DimensionHeight.Overworld.MinY, DimensionHeight.Overworld.MaxY, DimensionHeight.Overworld.SectionCount));
        Assert.Equal((0, 127, 8), (DimensionHeight.Nether.MinY, DimensionHeight.Nether.MaxY, DimensionHeight.Nether.SectionCount));
        Assert.Equal((0, 255, 16), (DimensionHeight.End.MinY, DimensionHeight.End.MaxY, DimensionHeight.End.SectionCount));
        Assert.Equal(-4, DimensionHeight.Overworld.MinSectionIndex);
        Assert.Equal(0, DimensionHeight.Nether.MinSectionIndex);
    }

    [Fact]
    public void A_column_follows_its_dimension_height()
    {
        Blocks.EnsureLoaded();
        var nether = new WorldColumn(new ChunkCoord(0, 0), Dimension.NetherWireId, 8);

        Assert.Equal(8, nether.SectionCount);
        Assert.True(nether.Set(1, 127, 1, Blocks.Stone));
        Assert.False(nether.Set(1, 128, 1, Blocks.Stone));
        Assert.False(nether.Set(1, -1, 1, Blocks.Stone));
        Assert.Equal(Blocks.Stone, nether.Get(1, 127, 1));
        Assert.Equal(16, new WorldColumn(new ChunkCoord(0, 0), Dimension.EndWireId, 9).SectionCount);
    }

    [Theory]
    [InlineData(Dimension.NetherWireId, 8)]
    [InlineData(Dimension.EndWireId, 16)]
    public void A_column_sends_its_dimension_sub_chunk_indices_and_one_biome_section_per_section(int dimension, int sections)
    {
        Blocks.EnsureLoaded();
        var column = new WorldColumn(new ChunkCoord(0, 0), dimension, biomeNetworkId: 9);
        column.Set(0, 5, 0, Blocks.Stone);

        var wire = column.GetWire();

        Assert.Equal(1, wire.SubChunkCount);
        Assert.Equal(0, wire.Payload[2]); // the absolute sub-chunk y of the first section: 0, not the overworld's -4
        var tail = wire.Payload.AsSpan(wire.Payload.Length - (2 * sections + 1));
        for (var i = 0; i < sections; i++)
        {
            Assert.Equal(1, tail[2 * i]);
            Assert.Equal(18, tail[2 * i + 1]); // biome 9, as a zigzag varint
        }

        Assert.Equal(0, tail[^1]);
    }

    [Theory]
    [InlineData(Dimension.NetherWireId, 120)]
    [InlineData(Dimension.EndWireId, 250)]
    public void A_column_with_an_entity_and_a_fall_round_trips_in_its_dimension(int dimension, int y)
    {
        Blocks.EnsureLoaded();
        var column = new WorldColumn(new ChunkCoord(2, -1), dimension, 8);
        column.Set(32, y, -10, Blocks.Stone);
        column.SetEntity(32, y, -10, new FurnaceEntity());
        column.AddPendingFall(3, 4, y - 1, Blocks.Sand);

        var decoded = ColumnCodec.Decode(ColumnCodec.Encode(column, Blocks.Palette), column.Coord, dimension, Blocks.Palette);

        Assert.Equal(Blocks.Stone, decoded.Get(32, y, -10));
        Assert.True(decoded.TryGetEntity(32, y, -10, out _));
        Assert.Equal(y - 1, Assert.Single(decoded.PendingFalls).OriginY);
    }

    [Fact]
    public async Task A_level_takes_one_world_per_dimension_and_they_store_apart()
    {
        Blocks.EnsureLoaded();
        var storage = new InMemoryChunkStorage();
        var overworld = new World.World(storage);
        var nether = new World.World(storage, terrain: new TestNetherTerrain(), level: overworld.Level, dimensionId: Dimension.NetherWireId);

        Assert.Same(nether, overworld.Level.Nether);
        Assert.Equal(new[] { overworld, nether }, overworld.Level.Dimensions);
        Assert.Same(overworld.Persistence, nether.Persistence);
        Assert.Equal(DimensionHeight.Nether, nether.Height);
        Assert.Throws<InvalidOperationException>(() =>
            new World.World(storage, terrain: new TestNetherTerrain(), level: overworld.Level, dimensionId: Dimension.NetherWireId));

        _ = await nether.GetOrCreateColumnAsync(0, 0);
        _ = await overworld.GetOrCreateColumnAsync(0, 0);
        nether.SetBlock(1, 50, 1, Blocks.Stone);
        Assert.False(nether.TrySetBlock(1, 200, 1, Blocks.Stone));
        await nether.FlushPersistenceAsync();
        await overworld.FlushPersistenceAsync();

        Assert.NotNull(await storage.GetColumnAsync(new ChunkCoord(0, 0), Dimension.NetherWireId));
        Assert.Null(await storage.GetColumnAsync(new ChunkCoord(0, 0)));
        Assert.Equal(Blocks.Air, overworld.GetBlock(1, 50, 1));
    }

    [Fact]
    public void Another_dimension_cannot_come_before_the_overworld()
    {
        var level = new Level();
        Assert.Throws<InvalidOperationException>(() =>
            new World.World(new InMemoryChunkStorage(), terrain: new TestNetherTerrain(), level: level, dimensionId: Dimension.NetherWireId));
    }

    [Fact]
    public void A_scoped_system_is_ticked_with_only_the_players_of_its_dimension()
    {
        var fx = new IntentTestFixture();
        var nether = new World.World(new InMemoryChunkStorage(), terrain: new TestNetherTerrain(), level: fx.World.Level,
            dimensionId: Dimension.NetherWireId);
        var player = fx.AddInGamePlayer("walker");
        var inOverworld = new RecordingSystem();
        var inNether = new RecordingSystem();

        new DimensionScopedSystem(inOverworld, fx.World).Tick(fx.Clock, [player]);
        new DimensionScopedSystem(inNether, nether).Tick(fx.Clock, [player]);

        Assert.Equal(new[] { player }, inOverworld.Seen);
        Assert.Empty(inNether.Seen);
    }

    [Fact]
    public void The_composition_registers_each_world_system_once_per_dimension_in_order()
    {
        var fx = new IntentTestFixture();
        var nether = new World.World(new InMemoryChunkStorage(), terrain: new TestNetherTerrain(), level: fx.World.Level,
            dimensionId: Dimension.NetherWireId);

        var module = fx.Runtime.RegisterGameplay();

        var edits = fx.Runtime.Loop.Systems.OfType<DimensionScopedSystem>().Where(s => s.Inner is BlockEditSystem).ToList();
        Assert.Equal(new[] { fx.World, nether }, edits.Select(s => s.World));
        var streams = fx.Runtime.Loop.Systems.OfType<DimensionScopedSystem>().Where(s => s.Inner is ChunkStreamSystem).ToList();
        Assert.Equal(new[] { fx.World, nether }, streams.Select(s => s.World));
        Assert.Equal(2, module.Gravities.Count);
        // The instances of one system sit together: the overworld's block edit is followed by the Nether's.
        var systems = fx.Runtime.Loop.Systems.ToList();
        Assert.Equal(systems.IndexOf(edits[0]) + 1, systems.IndexOf(edits[1]));
        // Actors live in the overworld: the entity systems are scoped to it.
        Assert.All(fx.Runtime.Loop.Systems.OfType<DimensionScopedSystem>().Where(s => s.Inner is Gameplay.Entities.ZombieSystem),
            s => Assert.Same(fx.World, s.World));
    }
}
