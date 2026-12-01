using Xunit;
using Zenith.Gameplay.Inventory;
using Zenith.Gameplay.Policy;
using Zenith.Gameplay.Survival;
using Zenith.Gameplay.WorldInteraction;
using Zenith.Gameplay.WorldInteraction.RandomTicks;
using Zenith.Player;
using Zenith.World;

namespace Zenith.Tests;

public sealed class FarmlandAndClimateTests
{
    public FarmlandAndClimateTests() => Blocks.EnsureLoaded();

    private sealed class FixedBiomeTerrain(OverworldBiomeKind biome) : ITerrainProvider
    {
        public TerrainColumn GetBaseColumn(int chunkX, int chunkZ) => FlatTerrainProvider.Instance.GetBaseColumn(chunkX, chunkZ);
        public int SampleBaseBlock(int x, int y, int z) => FlatTerrainProvider.Instance.SampleBaseBlock(x, y, z);
        public int SampleSpawnFeetY(int x, int z) => 64;
        public OverworldBiomeKind SampleBiome(int x, int z) => biome;
    }

    private sealed class DenyCellPolicy : IBlockEditPolicy
    {
        private readonly int _x;
        private readonly int _y;
        private readonly int _z;

        public DenyCellPolicy(int x, int y, int z) => (_x, _y, _z) = (x, y, z);

        public PolicyDecision Evaluate(in BlockEditProposal proposal)
        {
            foreach (var cell in proposal.Cells)
                if (cell.X == _x && cell.Y == _y && cell.Z == _z)
                    return PolicyDecision.Deny("protected");
            return PolicyDecision.Allow;
        }
    }

    private static async Task<World.World> WorldIn(OverworldBiomeKind biome, int floorY = 63)
    {
        var world = new World.World(new InMemoryChunkStorage(), terrain: new FixedBiomeTerrain(biome));
        await world.GetOrCreateColumnAsync(0, 0);
        for (var x = 0; x < 16; x++)
            for (var z = 0; z < 16; z++)
            {
                world.SetBlock(x, floorY, z, Blocks.Stone);
                for (var y = floorY + 1; y <= DimensionHeight.Overworld.MaxY; y++)
                    world.SetBlock(x, y, z, Blocks.Air);
            }

        return world;
    }

    [Fact]
    public async Task BlockEntityStore_ensures_fetches_and_removes_typed_entities_per_column()
    {
        var world = new World.World(new InMemoryChunkStorage());
        var col = await world.GetOrCreateColumnAsync(0, 0);
        var store = new BlockEntityStore<ContainerEntity>(world, static () => new ContainerEntity());

        Assert.False(store.TryGet(3, 64, 5, out _));
        var created = store.Ensure(3, 64, 5);
        Assert.Same(created, store.Ensure(3, 64, 5));
        Assert.True(store.TryGet(3, 64, 5, out var fetched));
        Assert.Same(created, fetched);

        col.ClearDirty();
        store.MarkDirty(3, 5);
        Assert.True(col.IsDirty);

        Assert.True(store.TryRemove(3, 64, 5, out var removed));
        Assert.Same(created, removed);
        Assert.False(store.TryGet(3, 64, 5, out _));
    }

    [Fact]
    public async Task Hoe_tills_dirt_and_grass_wears_durability_rejects_covered_soil_and_honours_policy()
    {
        var fx = new IntentTestFixture();
        await fx.World.GetOrCreateColumnAsync(0, 0);
        for (var x = 0; x < 16; x++)
            for (var z = 0; z < 16; z++)
                for (var y = 60; y <= 70; y++)
                    fx.World.SetBlock(x, y, z, Blocks.Air);

        fx.World.SetBlock(5, 63, 5, Blocks.Dirt);
        fx.World.SetBlock(6, 63, 5, Blocks.GrassBlock);
        fx.World.SetBlock(7, 63, 5, Blocks.Dirt);
        fx.World.SetBlock(7, 64, 5, Blocks.Stone); // covered
        fx.World.SetBlock(8, 63, 5, Blocks.Dirt);  // policy-protected

        var policies = new BlockEditPolicies();
        policies.Register(new DenyCellPolicy(8, 63, 5));
        var edits = new BlockEditSystem(fx.Players, fx.World, fx.Context.Durability, policies);

        var player = fx.AddInGamePlayer("farmer", GameMode.Survival);
        player.PositionX = 6.5f;
        player.PositionY = 64f;
        player.PositionZ = 6.5f;

        Assert.True(fx.Context.ItemPalette.TryGet("minecraft:wooden_hoe", out var hoeItemId));
        var hoe = StackId.FromItem(hoeItemId);
        Assert.True(Tools.IsHoe(hoe));
        Assert.True(player.Inventory.TrySet(0, hoe, 1));

        // Till dirt -> farmland, hoe wears 1 point.
        Assert.True(player.Intents.SubmitBlockEdit(BlockEditIntent.Till(5, 63, 5, 0, hoe)));
        edits.Tick(fx.Clock, fx.Players.Online);
        Assert.True(Blocks.IsFarmland(fx.World.GetBlock(5, 63, 5)));
        Assert.Equal(1, player.Inventory.Get(0).Id.Damage);

        // Till grass_block -> farmland, hoe wears to 2 points.
        var wornHoe = player.Inventory.Get(0).Id;
        Assert.True(player.Intents.SubmitBlockEdit(BlockEditIntent.Till(6, 63, 5, 0, wornHoe)));
        edits.Tick(fx.Clock, fx.Players.Online);
        Assert.True(Blocks.IsFarmland(fx.World.GetBlock(6, 63, 5)));
        Assert.Equal(2, player.Inventory.Get(0).Id.Damage);

        // Covered dirt is rejected with zero wear.
        wornHoe = player.Inventory.Get(0).Id;
        Assert.True(player.Intents.SubmitBlockEdit(BlockEditIntent.Till(7, 63, 5, 0, wornHoe)));
        edits.Tick(fx.Clock, fx.Players.Online);
        Assert.Equal(Blocks.Dirt, fx.World.GetBlock(7, 63, 5));
        Assert.Equal(2, player.Inventory.Get(0).Id.Damage);

        // Protected dirt is denied by policy with zero wear.
        Assert.True(player.Intents.SubmitBlockEdit(BlockEditIntent.Till(8, 63, 5, 0, wornHoe)));
        edits.Tick(fx.Clock, fx.Players.Online);
        Assert.Equal(Blocks.Dirt, fx.World.GetBlock(8, 63, 5));
        Assert.Equal(2, player.Inventory.Get(0).Id.Damage);
    }

    [Fact]
    public async Task Wheat_seeds_plant_only_on_farmland_grow_in_light_and_yield_mature_loot()
    {
        var fx = new IntentTestFixture();
        await fx.World.GetOrCreateColumnAsync(0, 0);
        for (var x = 0; x < 16; x++)
            for (var z = 0; z < 16; z++)
                for (var y = 60; y <= DimensionHeight.Overworld.MaxY; y++)
                    fx.World.SetBlock(x, y, z, Blocks.Air);

        var wetFarmland = Blocks.Farmland;
        Assert.True(Blocks.Catalog.States.TrySet(ref wetFarmland, StateKeys.MoisturizedAmount, 7));
        fx.World.SetBlock(5, 63, 5, wetFarmland);
        fx.World.SetBlock(6, 63, 5, Blocks.Dirt);

        var edits = new BlockEditSystem(fx.Players, fx.World, fx.Context.Durability);
        var player = fx.AddInGamePlayer("planter", GameMode.Survival);
        player.PositionX = 5.5f;
        player.PositionY = 64f;
        player.PositionZ = 6.5f;

        Assert.True(fx.Context.ItemPalette.TryGet(ItemNames.WheatSeeds, out var seedsId));
        Assert.True(fx.Context.ItemPalette.TryGet("minecraft:wheat", out var wheatItemId));
        var seeds = StackId.FromItem(seedsId);
        Assert.True(player.Inventory.TrySet(0, seeds, 2));

        // Planting wheat on plain dirt is rejected without consuming seeds.
        Assert.True(player.Intents.SubmitBlockEdit(BlockEditIntent.Set(6, 64, 5, Blocks.Wheat, 0, seeds)));
        edits.Tick(fx.Clock, fx.Players.Online);
        Assert.True(Blocks.IsAir(fx.World.GetBlock(6, 64, 5)));
        Assert.Equal(2, player.Inventory.Get(0).Count);

        // Planting wheat on farmland consumes 1 seed and starts at growth 0.
        Assert.True(player.Intents.SubmitBlockEdit(BlockEditIntent.Set(5, 64, 5, Blocks.Wheat, 0, seeds)));
        edits.Tick(fx.Clock, fx.Players.Online);
        var cropId = fx.World.GetBlock(5, 64, 5);
        Assert.True(Blocks.IsCrop(cropId));
        Assert.Equal(0, Blocks.Catalog.States.Int(cropId, StateKeys.CropGrowth));
        Assert.Equal(1, player.Inventory.Get(0).Count);

        // Immature wheat drops only 1 wheat_seeds.
        var drops = new List<BlockDrop>();
        BlockLoot.Roll(cropId, new Random(1), drops);
        Assert.Single(drops);
        Assert.Equal(seeds, drops[0].Id);
        Assert.Equal(1, drops[0].Count);

        // Pitch darkness at midnight (with roof) prevents crop growth.
        fx.World.SetBlock(5, 70, 5, Blocks.Stone);
        var changes = new List<(int X, int Y, int Z, int BlockRuntimeId)>();
        var ctx = new RandomTickContext(fx.World, new Random(7), changes, new EnvironmentChangePolicies()) { WorldTime = 18000 };
        var growth = new CropGrowthBehavior();
        for (var i = 0; i < 40; i++)
        {
            ctx.Aim(5, 64, 5, fx.World.GetBlock(5, 64, 5));
            growth.OnRandomTick(ctx);
        }
        Assert.Equal(0, Blocks.Catalog.States.Int(fx.World.GetBlock(5, 64, 5), StateKeys.CropGrowth));

        // Open sky at noon grows wheat to maturity (growth = 7).
        fx.World.SetBlock(5, 70, 5, Blocks.Air);
        ctx.WorldTime = 6000;
        for (var i = 0; i < 200 && Blocks.Catalog.States.Int(fx.World.GetBlock(5, 64, 5), StateKeys.CropGrowth) < 7; i++)
        {
            ctx.Aim(5, 64, 5, fx.World.GetBlock(5, 64, 5));
            growth.OnRandomTick(ctx);
        }

        var matureId = fx.World.GetBlock(5, 64, 5);
        Assert.Equal(7, Blocks.Catalog.States.Int(matureId, StateKeys.CropGrowth));

        drops.Clear();
        BlockLoot.Roll(matureId, new Random(2), drops);
        Assert.Contains(drops, d => d.Id == StackId.FromItem(wheatItemId) && d.Count == 1);
        Assert.Contains(drops, d => d.Id == seeds && d.Count >= 1);
    }

    [Fact]
    public async Task Farmland_hydrates_from_water_or_rain_decays_when_dry_and_turns_to_dirt_under_solid_or_trample()
    {
        var fx = new IntentTestFixture();
        await fx.World.GetOrCreateColumnAsync(0, 0);
        for (var x = 0; x < 16; x++)
            for (var z = 0; z < 16; z++)
                for (var y = 60; y <= DimensionHeight.Overworld.MaxY; y++)
                    fx.World.SetBlock(x, y, z, Blocks.Air);

        var behavior = new FarmlandBehavior();
        var ctx = new RandomTickContext(fx.World, new Random(3), [], new EnvironmentChangePolicies());

        // Nearby water within 4 blocks hydrates farmland to 7.
        fx.World.SetBlock(4, 63, 4, Blocks.Farmland);
        fx.World.SetBlock(8, 63, 4, Blocks.Water);
        ctx.Aim(4, 63, 4, fx.World.GetBlock(4, 63, 4));
        behavior.OnRandomTick(ctx);
        Assert.Equal(7, Blocks.Catalog.States.Int(fx.World.GetBlock(4, 63, 4), StateKeys.MoisturizedAmount));

        // Remove water: moisture steps down to 0 over 7 ticks, then reverts to dirt on the 8th when empty.
        fx.World.SetBlock(8, 63, 4, Blocks.Air);
        for (var expected = 6; expected >= 0; expected--)
        {
            ctx.Aim(4, 63, 4, fx.World.GetBlock(4, 63, 4));
            behavior.OnRandomTick(ctx);
            Assert.Equal(expected, Blocks.Catalog.States.Int(fx.World.GetBlock(4, 63, 4), StateKeys.MoisturizedAmount));
        }

        // With wheat standing on top, dry farmland stays farmland; removing wheat lets it revert to dirt.
        fx.World.SetBlock(4, 64, 4, Blocks.Wheat);
        ctx.Aim(4, 63, 4, fx.World.GetBlock(4, 63, 4));
        behavior.OnRandomTick(ctx);
        Assert.True(Blocks.IsFarmland(fx.World.GetBlock(4, 63, 4)));

        fx.World.SetBlock(4, 64, 4, Blocks.Air);
        ctx.Aim(4, 63, 4, fx.World.GetBlock(4, 63, 4));
        behavior.OnRandomTick(ctx);
        Assert.Equal(Blocks.Dirt, fx.World.GetBlock(4, 63, 4));

        // Positional rain hydrates dry farmland to 7.
        fx.World.SetBlock(4, 63, 4, Blocks.Farmland);
        fx.World.Level.Weather.Set(1, 5000);
        ctx.Aim(4, 63, 4, fx.World.GetBlock(4, 63, 4));
        behavior.OnRandomTick(ctx);
        Assert.Equal(7, Blocks.Catalog.States.Int(fx.World.GetBlock(4, 63, 4), StateKeys.MoisturizedAmount));
        fx.World.Level.Weather.Set(0, 5000);

        // Placing a solid block above farmland turns the farmland back into dirt via BlockUpdateSystem.
        while (fx.World.BlockUpdates.TryDequeue(out _, out _, out _)) { }
        var updates = new BlockUpdateSystem(fx.World, fx.Players, fx.Context.EnvironmentPolicies, new Random(1));
        fx.World.TrySetBlock(4, 64, 4, Blocks.Stone);
        updates.Tick(fx.Clock, fx.Players.Online);
        Assert.Equal(Blocks.Dirt, fx.World.GetBlock(4, 63, 4));

        // Fall trampling: landing from > 1 block onto farmland reverts it to dirt, breaks the crop above, and honours policy.
        fx.World.SetBlock(6, 63, 6, Blocks.Farmland);
        fx.World.SetBlock(6, 64, 6, Blocks.Wheat);
        fx.World.SetBlock(10, 63, 6, Blocks.Farmland); // protected cell
        fx.World.SetBlock(10, 64, 6, Blocks.Wheat);
        while (fx.World.BlockUpdates.TryDequeue(out _, out _, out _)) { }

        var policies = new BlockEditPolicies();
        policies.Register(new DenyCellPolicy(10, 63, 6));
        var movement = new MovementSystem(fx.Players);
        var edits = new BlockEditSystem(fx.Players, fx.World, fx.Context.Durability, policies);

        var jumper = fx.AddInGamePlayer("jumper", GameMode.Survival);
        jumper.PositionX = 6.5f;
        jumper.PositionY = 66f;
        jumper.PositionZ = 6.5f;
        jumper.IsOnGround = false;
        jumper.FallPeakY = 66f;

        var land = MovementInputState.From(6.5f, 63.9375f, 6.5f, 0f, 0f);
        jumper.Intents.SubmitMovementInput(land);
        movement.Tick(fx.Clock, fx.Players.Online);
        edits.Tick(fx.Clock, fx.Players.Online);
        updates.Tick(fx.Clock, fx.Players.Online);

        Assert.Equal(Blocks.Dirt, fx.World.GetBlock(6, 63, 6));
        Assert.True(Blocks.IsAir(fx.World.GetBlock(6, 64, 6)));
        Assert.Single(fx.World.FloorDrops.SnapshotViews());

        // Protected farmland survives fall trampling with its crop intact.
        jumper.PositionX = 10.5f;
        jumper.PositionY = 66f;
        jumper.PositionZ = 6.5f;
        jumper.IsOnGround = false;
        jumper.FallPeakY = 66f;

        var landProtected = MovementInputState.From(10.5f, 63.9375f, 6.5f, 0f, 0f);
        jumper.Intents.SubmitMovementInput(landProtected);
        movement.Tick(fx.Clock, fx.Players.Online);
        edits.Tick(fx.Clock, fx.Players.Online);
        updates.Tick(fx.Clock, fx.Players.Online);

        Assert.True(Blocks.IsFarmland(fx.World.GetBlock(10, 63, 6)));
        Assert.True(Blocks.IsCrop(fx.World.GetBlock(10, 64, 6)));
    }

    [Fact]
    public async Task Cold_shore_water_freezes_snow_accumulates_to_biome_cap_and_torch_melts_ice_and_snow()
    {
        // Hills at Y=100 has temperature 0.14 <= 0.15 and snowAccumulation [0.0, 0.25] (up to 2 layers: height 0 -> 1).
        var hills = await WorldIn(OverworldBiomeKind.Hills, floorY: 99);
        var col = await hills.GetOrCreateColumnAsync(0, 0);

        // Carve a 1-block pond at (8, 99, 8) over a stone floor surrounded by stone shores; verify water section itself has zero random-tickable cells.
        hills.SetBlock(8, 98, 8, Blocks.Stone);
        hills.SetBlock(8, 99, 8, Blocks.Water);
        var pondSectionIndex = (99 - DimensionHeight.Overworld.MinY) >> 4;
        var pondSection = col.SectionAt(pondSectionIndex)!;
        Assert.Equal(0, pondSection.RandomTickableCount);
        Assert.Equal(0, col.RandomTickMask & (1 << pondSectionIndex));

        hills.Level.Weather.Set(1, 10000);
        var ctx = new RandomTickContext(hills, new Random(11), [], new EnvironmentChangePolicies());
        for (var i = 0; i < 400; i++)
            ClimateSurfacePass.SampleColumn(col, ctx, attempts: 64);

        // Shore water froze into ice, and surrounding stone accumulated 2 snow layers (SnowHeight == 1), never exceeding Hills' 0.25 cap.
        Assert.Equal(Blocks.Ice, hills.GetBlock(8, 99, 8));
        var snowCell = hills.GetBlock(4, 100, 4);
        Assert.True(Blocks.IsSnowLayer(snowCell));
        Assert.Equal(1, Blocks.Catalog.States.Int(snowCell, StateKeys.SnowHeight));

        // Torch adjacent to ice and snow raises block light > 11 (adjacent to 14 -> 13) and melts them back to water / air.
        hills.SetBlock(8, 100, 7, Blocks.Torch);
        hills.SetBlock(4, 100, 3, Blocks.Torch);
        Assert.True(hills.Environment.BlockLight(8, 99, 8) > IceMeltBehavior.MeltBlockLightThreshold);
        Assert.True(hills.Environment.BlockLight(4, 100, 4) > IceMeltBehavior.MeltBlockLightThreshold);

        ctx.Aim(8, 99, 8, hills.GetBlock(8, 99, 8));
        new IceMeltBehavior().OnRandomTick(ctx);
        Assert.Equal(Blocks.Water, hills.GetBlock(8, 99, 8));

        // Suspended ice with open air beneath melts into air rather than pouring water.
        hills.SetBlock(8, 98, 8, Blocks.Air);
        hills.SetBlock(8, 99, 8, Blocks.Ice);
        ctx.Aim(8, 99, 8, hills.GetBlock(8, 99, 8));
        new IceMeltBehavior().OnRandomTick(ctx);
        Assert.True(Blocks.IsAir(hills.GetBlock(8, 99, 8)));

        ctx.Aim(4, 100, 4, hills.GetBlock(4, 100, 4));
        new SnowMeltBehavior().OnRandomTick(ctx);
        Assert.True(Blocks.IsAir(hills.GetBlock(4, 100, 4)));
    }
}
