using Xunit;
using Zenith.Ecs;
using Zenith.Gameplay.Entities;
using Zenith.Gameplay.Inventory;
using Zenith.Gameplay.Policy;
using Zenith.Gameplay.Ports;
using Zenith.Gameplay.Survival;
using Zenith.Gameplay.WorldInteraction;
using Zenith.Gameplay.WorldInteraction.Fluids;
using Zenith.Player;
using Zenith.World;
using static Zenith.Tests.IntentTestHelpers;

namespace Zenith.Tests;

/// <summary>
/// ADR §188: the campfire and the soul campfire cook four foods without a window, drop them cooked, are put out by a shovel or a water
/// splash and lit again by flint and steel, set a body standing in them alight, and drop what lies on them when broken.
/// </summary>
public sealed class CampfireTests
{
    private const int X = 2, Y = 64, Z = 2;

    private static int Block(string name)
    {
        Assert.True(Blocks.TryGetDefaultRuntimeId(name, out var rid), name);
        return rid;
    }

    private static StackId Item(IntentTestFixture fx, string name) => FurnaceRecipes.StackOf(name, fx.Context.ItemPalette);

    private static (IntentTestFixture Fx, Player.Player Player, RecordingClientChannel Recorder) Scene(string block = "minecraft:campfire",
        GameMode mode = GameMode.Survival)
    {
        var fx = new IntentTestFixture();
        fx.World.SetBlock(X, Y - 1, Z, Blocks.Stone);
        fx.World.SetBlock(X, Y, Z, Block(block));
        fx.World.Campfires.Ensure(X, Y, Z);
        var player = fx.AddInGamePlayer("cook", mode);
        player.Inventory.Clear();
        player.PositionX = X + 0.5f;
        player.PositionY = Y;
        player.PositionZ = Z + 2.5f;
        var recorder = new RecordingClientChannel();
        player.AttachClient(recorder);
        player.Chunks.RememberMany([(0, 0)]);
        return (fx, player, recorder);
    }

    private static BlockEditSystem Edits(IntentTestFixture fx, BlockEditPolicies? policies = null) =>
        policies is null
            ? new BlockEditSystem(fx.Players, fx.World, fx.Context.Durability)
            : new BlockEditSystem(fx.Players, fx.World, fx.Context.Durability, policies, fx.Context.EventBus);

    private static void UseHeld(IntentTestFixture fx, Player.Player player, BlockEditPolicies? policies = null)
    {
        Assert.True(player.Intents.SubmitBlockEdit(BlockEditIntent.CampfireUse(X, Y, Z, 0, player.Inventory.Get(0).Id)));
        Edits(fx, policies).Tick(fx.Clock, fx.Players.Online);
    }

    private static void Cook(IntentTestFixture fx, int ticks)
    {
        var system = new CampfireSystem(fx.World, fx.Players, FurnaceRecipes.Current);
        for (var i = 0; i < ticks; i++)
        {
            fx.Clock.Advance();
            system.Tick(fx.Clock, fx.Players.Online);
        }
    }

    private static CampfireEntity Entity(IntentTestFixture fx)
    {
        Assert.True(fx.World.Campfires.TryGet(X, Y, Z, out var campfire));
        return campfire;
    }

    [Fact]
    public void A_campfire_is_placed_lit_and_facing_the_player()
    {
        foreach (var name in new[] { "minecraft:campfire", "minecraft:soul_campfire" })
        {
            var block = Block(name);
            Assert.True(CampfireType.IsLit(block), name);
            Assert.False(CampfireType.IsLit(CampfireType.WithExtinguished(block, true)));
            Assert.True(BlockShapes.TryResolve(block, 1, 0.5f, 90f, out var placed));
            Assert.True(Blocks.Catalog.States.TryGet(placed, StateKeys.CardinalDirection, out var facing));
            Assert.Equal(Cardinal.East, facing);
            Assert.True(CampfireType.IsLit(placed));
        }
    }

    [Fact]
    public void Placing_a_campfire_gives_it_its_block_entity()
    {
        var fx = new IntentTestFixture();
        var player = fx.AddInGamePlayer("placer");
        StandForPlace(player, X, Y, Z);
        Assert.True(player.Inventory.TrySet(0, Item(fx, "minecraft:campfire"), 1));

        Assert.True(player.Intents.SubmitBlockEdit(BlockEditIntent.Set(X, Y, Z, Block("minecraft:campfire"), hotbarSlot: 0)));
        Edits(fx).Tick(fx.Clock, fx.Players.Online);

        Assert.True(CampfireType.IsCampfire(fx.World.GetBlock(X, Y, Z)));
        Assert.True(fx.World.Campfires.TryGet(X, Y, Z, out _));
    }

    [Fact]
    public void Food_goes_on_cooks_for_thirty_seconds_and_drops_cooked()
    {
        var (fx, player, recorder) = Scene();
        Assert.True(player.Inventory.TrySet(0, Item(fx, "minecraft:beef"), 3));

        UseHeld(fx, player);

        Assert.Equal(2, player.Inventory.Get(0).Count);
        Assert.Equal(new InventorySlot(Item(fx, "minecraft:beef"), 1), Entity(fx).Slots[0]);
        var shown = Assert.Single(recorder.Of("SendCampfireActor"));
        var items = (IReadOnlyList<CampfireItem?>)shown[3]!;
        Assert.Equal("minecraft:beef", items[0]!.Value.Name);
        Assert.Null(items[1]);

        Cook(fx, CampfireType.CookTicks);
        Assert.Empty(fx.World.FloorDrops.Snapshot());

        Cook(fx, 1);
        Assert.True(Entity(fx).Slots[0].IsEmpty);
        var drop = Assert.Single(fx.World.FloorDrops.Snapshot());
        Assert.Equal(Item(fx, "minecraft:cooked_beef"), drop.Id);
        Assert.Equal(2, recorder.Count("SendCampfireActor"));
    }

    [Fact]
    public void Four_foods_fit_and_a_fifth_stays_in_the_hand()
    {
        var (fx, player, _) = Scene("minecraft:soul_campfire");
        Assert.True(player.Inventory.TrySet(0, Item(fx, "minecraft:potato"), 5));

        for (var i = 0; i < 5; i++) UseHeld(fx, player);

        Assert.All(Entity(fx).Slots, slot => Assert.Equal(Item(fx, "minecraft:potato"), slot.Id));
        Assert.Equal(1, player.Inventory.Get(0).Count);
    }

    [Fact]
    public void Only_campfire_food_goes_on()
    {
        var fx = new IntentTestFixture();
        var campfire = Block("minecraft:campfire");
        Assert.Equal(Campfires.Use.Cook, Campfires.UseOf(campfire, Item(fx, "minecraft:salmon"), FurnaceRecipes.Current));
        Assert.Equal(Campfires.Use.Cook, Campfires.UseOf(campfire, Item(fx, "minecraft:kelp"), FurnaceRecipes.Current));
        Assert.Equal(Campfires.Use.None, Campfires.UseOf(campfire, Item(fx, "minecraft:raw_iron"), FurnaceRecipes.Current)); // a furnace recipe, not a campfire one
        Assert.Equal(Campfires.Use.None, Campfires.UseOf(campfire, Item(fx, "minecraft:stick"), FurnaceRecipes.Current));
        Assert.Equal(Campfires.Use.None, Campfires.UseOf(Blocks.Stone, Item(fx, "minecraft:beef"), FurnaceRecipes.Current));
    }

    [Fact]
    public void A_shovel_puts_it_out_and_food_on_it_stops_cooking_until_flint_and_steel_lights_it()
    {
        var (fx, player, _) = Scene();
        Entity(fx).Slots[0] = new InventorySlot(Item(fx, "minecraft:chicken"), 1);
        Entity(fx).CookTicks[0] = 10;
        Assert.True(player.Inventory.TrySet(0, Item(fx, "minecraft:iron_shovel"), 1));

        UseHeld(fx, player);
        var block = fx.World.GetBlock(X, Y, Z);
        Assert.True(CampfireType.IsCampfire(block));
        Assert.False(CampfireType.IsLit(block));
        Assert.Equal(1, player.Inventory.Get(0).Id.Damage);  // the shovel wears by one

        Cook(fx, 50);
        Assert.Equal(10, Entity(fx).CookTicks[0]);
        Assert.Empty(fx.World.FloorDrops.Snapshot());

        var flint = StackId.FromItem(fx.Context.ItemPalette.Require("minecraft:flint_and_steel"));
        Assert.True(player.Inventory.TrySet(0, flint, 1));
        Assert.True(player.Intents.SubmitBucket(new BucketIntent(X, Y, Z, 1, 0, flint)));
        new BucketSystem(fx.World, fx.Players, new BucketItems(fx.Context.ItemPalette), durability: fx.Context.Durability)
            .Tick(fx.Clock, fx.Players.Online);
        Assert.True(CampfireType.IsLit(fx.World.GetBlock(X, Y, Z)));
        Assert.True(Blocks.IsAir(fx.World.GetBlock(X, Y + 1, Z)));  // relit in place, no fire lit above it

        Cook(fx, 11);
        Assert.Equal(Item(fx, "minecraft:cooked_chicken"), Assert.Single(fx.World.FloorDrops.Snapshot()).Id);
    }

    [Fact]
    public void A_denied_campfire_use_changes_nothing()
    {
        var (fx, player, _) = Scene();
        Assert.True(player.Inventory.TrySet(0, Item(fx, "minecraft:iron_shovel"), 1));
        var lit = fx.World.GetBlock(X, Y, Z);
        var policies = new BlockEditPolicies();
        policies.Register(new DeniesAll());

        UseHeld(fx, player, policies);

        Assert.Equal(lit, fx.World.GetBlock(X, Y, Z));
        Assert.Equal(0, player.Inventory.Get(0).Id.Damage);
    }

    private sealed class DeniesAll : IBlockEditPolicy
    {
        public PolicyDecision Evaluate(in BlockEditProposal proposal) => PolicyDecision.Deny("no");
    }

    [Fact]
    public void A_water_splash_puts_a_lit_campfire_out()
    {
        var (fx, player, _) = Scene();
        var stores = new EntityRuntime();
        var damage = new DamageDispatch();
        var spatial = new PlayerSpatialIndex();
        var mobHazards = new HazardSystem(new LivingBodies(fx.Players, stores, damage), fx.World, fx.Context.ItemPalette, _ => false);
        var projectiles = new ProjectileSystem(fx.World, fx.Players, stores, damage, spatial);
        var splashWater = ProjectileConfig.SplashPotion(hit =>
            PotionSplash.DouseFire(hit, fx.World, fx.Context.EnvironmentPolicies, new LivingBodies(fx.Players, stores, damage)));

        projectiles.TrySpawn(splashWater, player.RuntimeId, X + 0.5f, Y + 1.2f, Z + 0.5f, 0f, -0.5f, 0f, fx.Players.Online);
        spatial.Rebuild(fx.Players.Online);
        projectiles.Tick(fx.Clock, fx.Players.Online);

        var block = fx.World.GetBlock(X, Y, Z);
        Assert.True(CampfireType.IsCampfire(block));
        Assert.False(CampfireType.IsLit(block));
    }

    [Fact]
    public void Standing_in_a_lit_campfire_sets_a_body_alight()
    {
        var (fx, _, _) = Scene();
        Assert.Equal(Burning.FireIgniteTicks, Burning.ContactAt(fx.World, X + 0.5f, Y + 0.4375f, Z + 0.5f));

        fx.World.SetBlock(X, Y, Z, CampfireType.WithExtinguished(fx.World.GetBlock(X, Y, Z), true));
        Assert.Equal(0, Burning.ContactAt(fx.World, X + 0.5f, Y + 0.4375f, Z + 0.5f));
    }

    [Fact]
    public void Breaking_a_campfire_drops_its_food_and_removes_its_entity()
    {
        var (fx, player, _) = Scene(mode: GameMode.Creative);
        Entity(fx).Slots[1] = new InventorySlot(Item(fx, "minecraft:mutton"), 1);
        Entity(fx).Slots[3] = new InventorySlot(Item(fx, "minecraft:cod"), 1);
        StandNear(player, X, Y, Z);

        Assert.True(player.Intents.SubmitBlockEdit(BlockEditIntent.Set(X, Y, Z, Blocks.Air)));
        Edits(fx).Tick(fx.Clock, fx.Players.Online);

        Assert.Equal(Blocks.Air, fx.World.GetBlock(X, Y, Z));
        Assert.False(fx.World.Campfires.TryGet(X, Y, Z, out _));
        var drops = fx.World.FloorDrops.Snapshot();
        Assert.Contains(drops, d => d.Id == Item(fx, "minecraft:mutton"));
        Assert.Contains(drops, d => d.Id == Item(fx, "minecraft:cod"));
    }

    [Fact]
    public void A_campfire_drops_two_charcoal_and_a_soul_campfire_soul_soil()
    {
        var fx = new IntentTestFixture();
        foreach (var (name, expected, count) in new[] { ("minecraft:campfire", "minecraft:charcoal", 2), ("minecraft:soul_campfire", "minecraft:soul_soil", 1) })
        {
            var drops = new List<BlockDrop>();
            BlockLoot.Roll(Block(name), new Random(1), drops);
            var drop = Assert.Single(drops);
            Assert.Equal(Item(fx, expected), drop.Id);
            Assert.Equal(count, drop.Count);
        }
    }

    [Fact]
    public void Food_on_a_campfire_survives_a_column_round_trip()
    {
        var (fx, _, _) = Scene();
        Entity(fx).Slots[2] = new InventorySlot(Item(fx, "minecraft:porkchop"), 1);
        Entity(fx).CookTicks[2] = 321;

        WorldColumn? column = null;
        fx.World.ForEachLoadedColumn(c => { if (c.Coord == new ChunkCoord(0, 0)) column = c; });
        Assert.NotNull(column);
        var decoded = ColumnCodec.Decode(ColumnCodec.Encode(column, fx.Context.BlockPalette), new ChunkCoord(0, 0), 0, fx.Context.BlockPalette);

        Assert.True(decoded.TryGetEntity(X, Y, Z, out var raw));
        var back = Assert.IsType<CampfireEntity>(raw);
        Assert.Equal(Entity(fx).Slots, back.Slots);
        Assert.Equal(321, back.CookTicks[2]);
    }
    private static void Click(IntentTestFixture fx, Player.Player player, int x, int y, int z, byte face)
    {
        new UseItemResolver(fx.World, fx.Context.ItemPalette, fx.Context.Buckets)
            .Resolve(player, 0, new UseItemRequest(UseItemAction.ClickBlock, x, y, z, face, 0, 0.5f), fx.Players.Online);
        Edits(fx).Tick(fx.Clock, fx.Players.Online);
    }

    [Fact]
    public void A_click_on_a_campfire_with_food_puts_it_on()
    {
        var (fx, player, _) = Scene();
        Assert.True(player.Inventory.TrySet(0, Item(fx, "minecraft:rabbit"), 2));

        Click(fx, player, X, Y, Z, face: 1);

        Assert.Equal(Item(fx, "minecraft:rabbit"), Entity(fx).Slots[0].Id);
        Assert.Equal(1, player.Inventory.Get(0).Count);
    }

    [Fact]
    public void A_click_with_the_campfire_item_places_the_block_facing_the_player()
    {
        var fx = new IntentTestFixture();
        fx.World.SetBlock(X, Y - 1, Z, Blocks.Stone);
        var player = fx.AddInGamePlayer("placer");
        StandForPlace(player, X, Y, Z);
        player.Yaw = 90f;
        Assert.True(player.Inventory.TrySet(0, Item(fx, "minecraft:soul_campfire"), 1));

        Click(fx, player, X, Y - 1, Z, face: 1);

        var placed = fx.World.GetBlock(X, Y, Z);
        Assert.True(CampfireType.TryOf(placed, out var type));
        Assert.Same(CampfireType.SoulCampfire, type);
        Assert.True(Blocks.Catalog.States.TryGet(placed, StateKeys.CardinalDirection, out var facing));
        Assert.Equal(Cardinal.East, facing);
        Assert.True(fx.World.Campfires.TryGet(X, Y, Z, out _));
        Assert.True(player.Inventory.Get(0).IsEmpty);
    }
}
