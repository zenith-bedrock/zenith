using Xunit;
using Zenith.Gameplay.Inventory;
using Zenith.Gameplay.Policy;
using Zenith.Gameplay.WorldInteraction;
using Zenith.Player;
using Zenith.World;
using static Zenith.Tests.IntentTestHelpers;

namespace Zenith.Tests;

/// <summary>
/// ADR §188: the furnace, blast furnace and smoker are block containers over one contract, with recipes from the BDS packs and fuel
/// times from PocketMine's Bedrock table. They smelt on the tick, show their lit block while fuel burns, and drop what they hold.
/// </summary>
public sealed class FurnaceTests
{
    private const int X = 2, Y = 64, Z = 2;

    private static int Block(string name)
    {
        Assert.True(Blocks.TryGetDefaultRuntimeId(name, out var rid), name);
        return rid;
    }

    private static StackId Item(IntentTestFixture fx, string name) => FurnaceRecipes.StackOf(name, fx.Context.ItemPalette);

    private static (FurnaceSystem System, FurnaceEntity Furnace) Furnace(IntentTestFixture fx, string block = "minecraft:furnace",
        EnvironmentChangePolicies? policies = null)
    {
        fx.World.SetBlock(X, Y, Z, Block(block));
        var furnace = fx.World.Furnaces.Ensure(X, Y, Z);
        var system = new FurnaceSystem(fx.World, FurnaceRecipes.LoadEmbedded(fx.Context.ItemPalette), FurnaceFuels.Current,
            policies ?? new EnvironmentChangePolicies());
        return (system, furnace);
    }

    private static void Run(IntentTestFixture fx, FurnaceSystem system, int ticks)
    {
        for (var i = 0; i < ticks; i++)
        {
            fx.Clock.Advance();
            system.Tick(fx.Clock, fx.Players.Online);
        }
    }

    private static Cardinal FacingOf(int block)
    {
        Assert.True(Blocks.Catalog.States.TryGet(block, StateKeys.CardinalDirection, out var facing));
        return facing;
    }

    [Fact]
    public void Recipes_and_fuels_load_from_the_embedded_tables()
    {
        var fx = new IntentTestFixture();
        var recipes = FurnaceRecipes.LoadEmbedded(fx.Context.ItemPalette);
        Assert.True(recipes.Count > 100);

        Assert.True(recipes.TryMatch(Item(fx, "minecraft:raw_iron"), FurnaceType.Furnace.Station, out var ingot, out var count));
        Assert.Equal(Item(fx, "minecraft:iron_ingot"), ingot);
        Assert.Equal(1, count);
        Assert.True(recipes.TryMatch(Item(fx, "minecraft:raw_iron"), FurnaceType.BlastFurnace.Station, out _, out _));
        Assert.False(recipes.TryMatch(Item(fx, "minecraft:raw_iron"), FurnaceType.Smoker.Station, out _, out _));
        Assert.True(recipes.TryMatch(Item(fx, "minecraft:beef"), FurnaceType.Smoker.Station, out var steak, out _));
        Assert.Equal(Item(fx, "minecraft:cooked_beef"), steak);
        Assert.False(recipes.TryMatch(Item(fx, "minecraft:beef"), FurnaceType.BlastFurnace.Station, out _, out _));
        // A block item smelts too: sand is its block's stack.
        Assert.True(recipes.TryMatch(StackId.FromBlock(Block("minecraft:sand")), FurnaceType.Furnace.Station, out var glass, out _));
        Assert.Equal(StackId.FromBlock(Block("minecraft:glass")), glass);

        var fuels = FurnaceFuels.Current;
        Assert.Equal(1600, fuels.TicksOf(Item(fx, "minecraft:coal")));      // by the coals tag
        Assert.Equal(1600, fuels.TicksOf(Item(fx, "minecraft:charcoal")));
        Assert.Equal(300, fuels.TicksOf(StackId.FromBlock(Block("minecraft:oak_planks")))); // by the planks tag
        Assert.Equal(100, fuels.TicksOf(Item(fx, "minecraft:stick")));
        Assert.Equal(20000, fuels.TicksOf(Item(fx, "minecraft:lava_bucket")));
        Assert.Equal(0, fuels.TicksOf(Item(fx, "minecraft:raw_iron")));
        Assert.Equal(Item(fx, "minecraft:bucket"), fuels.RemainderOf(Item(fx, "minecraft:lava_bucket")));
        Assert.True(fuels.RemainderOf(Item(fx, "minecraft:coal")).IsEmpty);
    }

    [Theory]
    [InlineData(0f, (int)Cardinal.North)]   // looking south: the front faces the player, north
    [InlineData(90f, (int)Cardinal.East)]
    [InlineData(180f, (int)Cardinal.South)]
    [InlineData(270f, (int)Cardinal.West)]
    public void A_placed_furnace_faces_the_player(float yaw, int front)
    {
        foreach (var name in new[] { "minecraft:furnace", "minecraft:blast_furnace", "minecraft:smoker" })
        {
            Assert.True(BlockShapes.TryResolve(Block(name), 1, 0.5f, yaw, out var placed), name);
            Assert.Equal((Cardinal)front, FacingOf(placed));
        }
    }

    [Fact]
    public void Placing_a_furnace_gives_it_its_block_entity()
    {
        var fx = new IntentTestFixture();
        var player = fx.AddInGamePlayer("placer");
        StandForPlace(player, X, Y, Z);
        Assert.True(player.Inventory.TrySetBlock(0, Block("minecraft:furnace"), 1));
        Assert.True(BlockShapes.TryResolve(Block("minecraft:furnace"), 1, 0.5f, 90f, out var placed));

        Assert.True(player.Intents.SubmitBlockEdit(BlockEditIntent.Set(X, Y, Z, placed, hotbarSlot: 0)));
        new BlockEditSystem(fx.Players, fx.World, fx.Context.Durability).Tick(fx.Clock, fx.Players.Online);

        Assert.Equal(placed, fx.World.GetBlock(X, Y, Z));
        Assert.True(fx.World.Furnaces.TryGet(X, Y, Z, out _));
    }

    [Fact]
    public void A_furnace_smelts_raw_iron_with_coal_and_shows_its_flame_while_it_burns()
    {
        var fx = new IntentTestFixture();
        var (system, furnace) = Furnace(fx);
        var east = fx.World.GetBlock(X, Y, Z);
        Assert.True(Blocks.Catalog.States.TrySet(ref east, StateKeys.CardinalDirection, Cardinal.East));
        fx.World.SetBlock(X, Y, Z, east);
        furnace.Slots[FurnaceEntity.IngredientSlot] = new InventorySlot(Item(fx, "minecraft:raw_iron"), 2);
        furnace.Slots[FurnaceEntity.FuelSlot] = new InventorySlot(Item(fx, "minecraft:coal"), 1);

        Run(fx, system, 1);
        Assert.True(furnace.Slots[FurnaceEntity.FuelSlot].IsEmpty);
        Assert.Equal(1600, furnace.BurnDuration);
        Assert.True(FurnaceType.TryOf(fx.World.GetBlock(X, Y, Z), out _, out var lit) && lit);
        Assert.Equal(Cardinal.East, FacingOf(fx.World.GetBlock(X, Y, Z)));

        Run(fx, system, FurnaceType.Furnace.CookTicks - 1);
        Assert.Equal(new InventorySlot(Item(fx, "minecraft:iron_ingot"), 1), furnace.Slots[FurnaceEntity.OutputSlot]);
        Assert.Equal(1, furnace.Slots[FurnaceEntity.IngredientSlot].Count);

        Run(fx, system, FurnaceType.Furnace.CookTicks);
        Assert.Equal(2, furnace.Slots[FurnaceEntity.OutputSlot].Count);
        Assert.True(furnace.Slots[FurnaceEntity.IngredientSlot].IsEmpty);
        Assert.Equal(0, furnace.CookTime);

        // The coal burns out (1600 ticks in all), and the furnace goes back to its unlit block, facing kept.
        Run(fx, system, 1600 - 2 * FurnaceType.Furnace.CookTicks);
        Assert.Equal(0, furnace.BurnTime);
        Assert.True(FurnaceType.TryOf(fx.World.GetBlock(X, Y, Z), out var type, out lit));
        Assert.Same(FurnaceType.Furnace, type);
        Assert.False(lit);
        Assert.Equal(Cardinal.East, FacingOf(fx.World.GetBlock(X, Y, Z)));
    }

    [Fact]
    public void A_blast_furnace_cooks_twice_as_fast_and_refuses_food()
    {
        var fx = new IntentTestFixture();
        var (system, furnace) = Furnace(fx, "minecraft:blast_furnace");
        furnace.Slots[FurnaceEntity.IngredientSlot] = new InventorySlot(Item(fx, "minecraft:beef"), 1);
        furnace.Slots[FurnaceEntity.FuelSlot] = new InventorySlot(Item(fx, "minecraft:coal"), 1);

        Run(fx, system, 5);
        Assert.Equal(1, furnace.Slots[FurnaceEntity.FuelSlot].Count); // nothing to smelt: no fuel is taken
        Assert.Equal(0, furnace.BurnTime);

        furnace.Slots[FurnaceEntity.IngredientSlot] = new InventorySlot(Item(fx, "minecraft:raw_iron"), 1);
        Run(fx, system, FurnaceType.BlastFurnace.CookTicks);
        Assert.Equal(new InventorySlot(Item(fx, "minecraft:iron_ingot"), 1), furnace.Slots[FurnaceEntity.OutputSlot]);
    }

    [Fact]
    public void A_full_output_stops_the_cooking()
    {
        var fx = new IntentTestFixture();
        var (system, furnace) = Furnace(fx);
        var ingot = Item(fx, "minecraft:iron_ingot");
        furnace.Slots[FurnaceEntity.IngredientSlot] = new InventorySlot(Item(fx, "minecraft:raw_iron"), 1);
        furnace.Slots[FurnaceEntity.FuelSlot] = new InventorySlot(Item(fx, "minecraft:coal"), 1);
        furnace.Slots[FurnaceEntity.OutputSlot] = new InventorySlot(ingot, ItemStackLimits.For(ingot));

        Run(fx, system, FurnaceType.Furnace.CookTicks + 1);
        Assert.Equal(1, furnace.Slots[FurnaceEntity.IngredientSlot].Count);
        Assert.Equal(1, furnace.Slots[FurnaceEntity.FuelSlot].Count);
    }

    [Fact]
    public void A_burnt_lava_bucket_leaves_its_bucket()
    {
        var fx = new IntentTestFixture();
        var (system, furnace) = Furnace(fx);
        furnace.Slots[FurnaceEntity.IngredientSlot] = new InventorySlot(Item(fx, "minecraft:raw_iron"), 1);
        furnace.Slots[FurnaceEntity.FuelSlot] = new InventorySlot(Item(fx, "minecraft:lava_bucket"), 1);

        Run(fx, system, 1);
        Assert.Equal(new InventorySlot(Item(fx, "minecraft:bucket"), 1), furnace.Slots[FurnaceEntity.FuelSlot]);
        Assert.Equal(20000 - 1, furnace.BurnTime);
    }

    [Fact]
    public void A_denied_lit_swap_keeps_the_block_but_the_furnace_still_smelts()
    {
        var fx = new IntentTestFixture();
        var policies = new EnvironmentChangePolicies();
        policies.Register(new DeniesSmelting());
        var (system, furnace) = Furnace(fx, policies: policies);
        var unlit = fx.World.GetBlock(X, Y, Z);
        furnace.Slots[FurnaceEntity.IngredientSlot] = new InventorySlot(Item(fx, "minecraft:raw_iron"), 1);
        furnace.Slots[FurnaceEntity.FuelSlot] = new InventorySlot(Item(fx, "minecraft:coal"), 1);

        Run(fx, system, FurnaceType.Furnace.CookTicks);

        Assert.Equal(unlit, fx.World.GetBlock(X, Y, Z));
        Assert.Equal(new InventorySlot(Item(fx, "minecraft:iron_ingot"), 1), furnace.Slots[FurnaceEntity.OutputSlot]);
    }

    private sealed class DeniesSmelting : IEnvironmentChangePolicy
    {
        public PolicyDecision Evaluate(in EnvironmentChangeProposal proposal) =>
            proposal.Cause == EnvironmentCause.Smelting ? PolicyDecision.Deny("no smelting") : PolicyDecision.Allow;
    }

    [Fact]
    public void The_window_takes_fuel_only_in_the_fuel_slot_and_nothing_into_the_output()
    {
        var fx = new IntentTestFixture();
        Furnace(fx, "minecraft:blast_furnace");
        var palette = fx.Context.ItemPalette;
        var container = new FurnaceContainer(fx.World, X, Y, Z, FurnaceType.BlastFurnace);
        var coal = new InventorySlot(Item(fx, "minecraft:coal"), 1);
        var ore = new InventorySlot(Item(fx, "minecraft:raw_iron"), 1);

        Assert.True(container.Accepts(FurnaceEntity.IngredientSlot, ore, palette));
        Assert.True(container.Accepts(FurnaceEntity.FuelSlot, coal, palette));
        Assert.True(container.Accepts(FurnaceEntity.FuelSlot, new InventorySlot(Item(fx, "minecraft:bucket"), 1), palette));
        Assert.False(container.Accepts(FurnaceEntity.FuelSlot, ore, palette));
        Assert.False(container.Accepts(FurnaceEntity.OutputSlot, ore, palette));
        Assert.True(container.IsTakeOnly(FurnaceEntity.OutputSlot));
        Assert.False(container.IsTakeOnly(FurnaceEntity.IngredientSlot));

        // Wire containers: the ingredient one is per kind (45 for a blast furnace), fuel 24, output 26.
        Assert.True(container.TryFromWire(45, 0, out var ingredient));
        Assert.Equal(FurnaceEntity.IngredientSlot, ingredient);
        Assert.False(container.TryFromWire(25, 0, out _));
        Assert.True(container.TryFromWire(24, 1, out var fuel));
        Assert.Equal(FurnaceEntity.FuelSlot, fuel);
        Assert.True(container.TryToWire(FurnaceEntity.OutputSlot, out var outputWire, out var outputSlot));
        Assert.Equal((26, 2), (outputWire, outputSlot));
    }

    [Fact]
    public void Opening_a_furnace_sends_its_window_slots_and_progress()
    {
        var fx = new IntentTestFixture();
        var (_, furnace) = Furnace(fx, "minecraft:smoker");
        furnace.BurnTime = 40;
        furnace.BurnDuration = 100;
        var player = fx.AddInGamePlayer("cook");
        var recorder = new RecordingClientChannel();
        player.PositionX = X + 0.5f;
        player.PositionY = Y;
        player.PositionZ = Z + 2.5f;
        player.AttachClient(recorder);

        Assert.True(player.Windows.SubmitWindowIntent(InventoryWindowIntent.OpenBlock(X, Y, Z, OpenContainerSession.TargetKind.BlockStorage)));
        fx.TickInventory();

        var open = Assert.Single(recorder.Of("SendBlockContainerOpen"));
        Assert.Equal(FurnaceType.Smoker.Window, (Zenith.Gameplay.Ports.WindowKind)open[1]!);
        Assert.Equal(1, recorder.Count("SendContainerContent"));
        var data = recorder.Of("SendContainerData").Select(a => ((int)a[1]!, Convert.ToInt32(a[2], System.Globalization.CultureInfo.InvariantCulture))).ToList();
        Assert.Contains((FurnaceContainer.PropertyBurnTime, 40), data);
        Assert.Contains((FurnaceContainer.PropertyBurnDuration, 100), data);
    }

    [Fact]
    public void Breaking_a_furnace_drops_what_it_holds_and_removes_its_entity()
    {
        var fx = new IntentTestFixture();
        var (_, furnace) = Furnace(fx);
        furnace.Slots[FurnaceEntity.IngredientSlot] = new InventorySlot(Item(fx, "minecraft:raw_iron"), 3);
        furnace.Slots[FurnaceEntity.OutputSlot] = new InventorySlot(Item(fx, "minecraft:iron_ingot"), 2);
        var player = fx.AddInGamePlayer("breaker", GameMode.Creative);
        StandNear(player, X, Y, Z);

        Assert.True(player.Intents.SubmitBlockEdit(BlockEditIntent.Set(X, Y, Z, Blocks.Air)));
        new BlockEditSystem(fx.Players, fx.World, fx.Context.Durability).Tick(fx.Clock, fx.Players.Online);

        Assert.Equal(Blocks.Air, fx.World.GetBlock(X, Y, Z));
        Assert.False(fx.World.Furnaces.TryGet(X, Y, Z, out _));
        var drops = fx.World.FloorDrops.Snapshot();
        Assert.Contains(drops, d => d.Id == Item(fx, "minecraft:raw_iron") && d.Count == 3);
        Assert.Contains(drops, d => d.Id == Item(fx, "minecraft:iron_ingot") && d.Count == 2);
    }

    [Fact]
    public void A_furnace_mid_smelt_survives_a_column_round_trip()
    {
        var fx = new IntentTestFixture();
        var (_, furnace) = Furnace(fx);
        furnace.Slots[FurnaceEntity.IngredientSlot] = new InventorySlot(Item(fx, "minecraft:raw_iron"), 5);
        furnace.Slots[FurnaceEntity.OutputSlot] = new InventorySlot(Item(fx, "minecraft:iron_ingot"), 1);
        furnace.CookTime = 77;
        furnace.BurnTime = 900;
        furnace.BurnDuration = 1600;
        furnace.StoredExperience = 2.45f;

        WorldColumn? column = null;
        fx.World.ForEachLoadedColumn(c => { if (c.Coord == new ChunkCoord(0, 0)) column = c; });
        Assert.NotNull(column);
        var decoded = ColumnCodec.Decode(ColumnCodec.Encode(column, fx.Context.BlockPalette), new ChunkCoord(0, 0), 0, fx.Context.BlockPalette);

        Assert.True(decoded.TryGetEntity(X, Y, Z, out var raw));
        var back = Assert.IsType<FurnaceEntity>(raw);
        Assert.Equal((77, 900, 1600), ((int)back.CookTime, (int)back.BurnTime, (int)back.BurnDuration));
        Assert.Equal(furnace.StoredExperience, back.StoredExperience);
        Assert.Equal(furnace.Slots, back.Slots);
    }
    private static int OrbPoints(IntentTestFixture fx) => fx.World.ExperienceOrbs.Active.Sum(o => o.Value);

    [Fact]
    public void Every_recipe_output_has_its_Bedrock_experience()
    {
        var fx = new IntentTestFixture();
        var recipes = FurnaceRecipes.LoadEmbedded(fx.Context.ItemPalette);
        Assert.Equal(0.7f, recipes.ExperienceOf(Item(fx, "minecraft:iron_ingot")));
        Assert.Equal(1.0f, recipes.ExperienceOf(Item(fx, "minecraft:gold_ingot")));
        Assert.Equal(0.35f, recipes.ExperienceOf(Item(fx, "minecraft:cooked_beef")));
        Assert.Equal(0.2f, recipes.ExperienceOf(Item(fx, "minecraft:green_dye")));   // Bedrock: 0.2 (Java gives 1)
        Assert.Equal(0.2f, recipes.ExperienceOf(Item(fx, "minecraft:lime_dye")));    // Bedrock: 0.2 (Java gives 0.1)
        Assert.Equal(2.0f, recipes.ExperienceOf(Item(fx, "minecraft:netherite_scrap")));
    }

    [Fact]
    public void Smelting_stores_the_experience_of_each_item_made()
    {
        var fx = new IntentTestFixture();
        var (system, furnace) = Furnace(fx);
        furnace.Slots[FurnaceEntity.IngredientSlot] = new InventorySlot(Item(fx, "minecraft:raw_gold"), 2);
        furnace.Slots[FurnaceEntity.FuelSlot] = new InventorySlot(Item(fx, "minecraft:coal"), 1);

        Run(fx, system, 2 * FurnaceType.Furnace.CookTicks);

        Assert.Equal(2, furnace.Slots[FurnaceEntity.OutputSlot].Count);
        Assert.Equal(2.0f, furnace.StoredExperience);
    }

    private static (IntentTestFixture Fx, Player.Player Player, FurnaceEntity Furnace) CookAt(float stored, int output)
    {
        var fx = new IntentTestFixture();
        var (_, furnace) = Furnace(fx);
        furnace.Slots[FurnaceEntity.OutputSlot] = new InventorySlot(Item(fx, "minecraft:iron_ingot"), output);
        furnace.StoredExperience = stored;
        var player = fx.AddInGamePlayer("cook");
        player.Inventory.Clear();
        player.PositionX = X + 0.5f;
        player.PositionY = Y;
        player.PositionZ = Z + 2.5f;
        player.AttachClient(new RecordingClientChannel());
        Assert.True(player.Windows.SubmitWindowIntent(InventoryWindowIntent.OpenBlock(X, Y, Z, OpenContainerSession.TargetKind.BlockStorage)));
        fx.TickInventory();
        Assert.NotNull(player.Windows.OpenBlockContainer);
        return (fx, player, furnace);
    }

    private static void TakeOutput(IntentTestFixture fx, Player.Player player, int count, int hotbar, int requestId)
    {
        var session = player.Windows.OpenContainer!.Value;
        Assert.True(player.Intents.SubmitInventoryStack(InventoryStackIntent.Create(requestId,
            [InventoryStackAction.Transfer(InventorySlotReference.OpenContainer(FurnaceEntity.OutputSlot), InventorySlotReference.Player(hotbar), count,
                new WireSlot(FurnaceType.OutputWire, FurnaceEntity.OutputSlot), new WireSlot(InventoryContainerMap.Hotbar, (byte)hotbar))],
            session.Generation, requiresOpenContainer: true, OpenContainerSession.TargetKind.BlockStorage)));
        fx.TickInventory();
    }

    [Fact]
    public void Taking_output_pays_its_share_of_the_stored_experience()
    {
        var (fx, player, furnace) = CookAt(stored: 8f, output: 10);

        TakeOutput(fx, player, 5, hotbar: 0, requestId: 1);
        Assert.Equal(5, player.Inventory.Get(0).Count);
        Assert.Equal(4, OrbPoints(fx));               // half the output: half of the 8 stored points
        Assert.Equal(4f, furnace.StoredExperience);   // the five left keep theirs

        TakeOutput(fx, player, 5, hotbar: 1, requestId: 2);
        Assert.True(furnace.Slots[FurnaceEntity.OutputSlot].IsEmpty);
        Assert.Equal(8, OrbPoints(fx));
        Assert.Equal(0f, furnace.StoredExperience);
    }

    [Fact]
    public void A_refused_take_pays_nothing()
    {
        var (fx, player, furnace) = CookAt(stored: 8f, output: 10);
        Assert.True(player.Inventory.TrySet(0, Item(fx, "minecraft:stick"), 1));

        TakeOutput(fx, player, 5, hotbar: 0, requestId: 1);   // the hotbar slot holds a stick: the request is refused

        Assert.Equal(10, furnace.Slots[FurnaceEntity.OutputSlot].Count);
        Assert.Equal(0, OrbPoints(fx));
        Assert.Equal(8f, furnace.StoredExperience);
    }

    [Fact]
    public void Breaking_a_furnace_lets_out_all_its_stored_experience()
    {
        var fx = new IntentTestFixture();
        var (_, furnace) = Furnace(fx);
        furnace.StoredExperience = 3f;
        var player = fx.AddInGamePlayer("breaker", GameMode.Creative);
        StandNear(player, X, Y, Z);

        Assert.True(player.Intents.SubmitBlockEdit(BlockEditIntent.Set(X, Y, Z, Blocks.Air)));
        new BlockEditSystem(fx.Players, fx.World, fx.Context.Durability).Tick(fx.Clock, fx.Players.Online);

        Assert.Equal(3, OrbPoints(fx));
    }

    [Fact]
    public void A_fraction_of_a_point_is_a_chance_of_one_more()
    {
        var fx = new IntentTestFixture();
        Furnace(fx);
        var container = new FurnaceContainer(fx.World, X, Y, Z, FurnaceType.Furnace);
        var paid = new List<int>();
        for (var seed = 0; seed < 200; seed++)
        {
            Assert.True(fx.World.Furnaces.TryGet(X, Y, Z, out var furnace));
            furnace.StoredExperience = 1.5f;
            paid.Add(container.ReleaseExperience(null, new Random(seed)));
            Assert.Equal(0f, furnace.StoredExperience);
        }
        Assert.All(paid, p => Assert.InRange(p, 1, 2));
        Assert.Contains(1, paid);
        Assert.Contains(2, paid);
    }
}
