using Xunit;
using Zenith.Ecs;
using Zenith.Gameplay.Entities;
using Zenith.Gameplay.Inventory;
using Zenith.Player;
using Zenith.World;

namespace Zenith.Tests;

/// <summary>ADR §404: rails stand on solid ground, are passable, and join the rails beside them when placed, as Falcon's BaseRailBlock.</summary>
public sealed class RailTests
{
    private static readonly int Y = (int)Blocks.FlatSpawnY;

    internal static int Rail(string name = "minecraft:rail", int direction = RailShape.NorthSouth)
    {
        Assert.True(Blocks.TryGetDefaultRuntimeId(name, out var id));
        Assert.True(Blocks.Catalog.States.TrySet(ref id, StateKeys.RailDirection, direction));
        return id;
    }

    /// <summary>Places a rail as a player's placement does: the shape's writes, then the rail and its neighbours' turns.</summary>
    internal static void Place(World.World world, int x, int y, int z, string name = "minecraft:rail")
    {
        var id = Rail(name);
        var extra = new List<BlockWrite>();
        BlockShapes.OnPlaced(world, x, y, z, id, extra);
        world.SetBlock(x, y, z, id);
        foreach (var write in extra) world.SetBlock(write.X, write.Y, write.Z, write.BlockRuntimeId);
    }

    private static int Direction(World.World world, int x, int y, int z) => RailShape.DirectionOf(world.GetBlock(x, y, z));

    [Fact]
    public void The_four_rails_are_rails_passable_and_stand_only_on_solid_ground()
    {
        var fx = new IntentTestFixture();
        foreach (var name in new[] { "minecraft:rail", "minecraft:golden_rail", "minecraft:detector_rail", "minecraft:activator_rail" })
        {
            var rail = Rail(name);
            Assert.True(RailShape.IsRail(rail));
            Assert.True(Blocks.IsPlaceable(rail));
            Assert.False(Blocks.BlocksMovement(rail));
            Assert.True(BlockShapes.CanExist(fx.World, 0, Y, 0, rail));
            Assert.False(BlockShapes.CanExist(fx.World, 0, Y + 5, 0, rail));
        }
    }

    [Fact]
    public void A_lone_rail_runs_north_south_and_a_second_one_beside_it_turns_both_east_west()
    {
        var fx = new IntentTestFixture();
        Place(fx.World, 0, Y, 0);
        Assert.Equal(RailShape.NorthSouth, Direction(fx.World, 0, Y, 0));

        Place(fx.World, 1, Y, 0);

        Assert.Equal(RailShape.EastWest, Direction(fx.World, 0, Y, 0));
        Assert.Equal(RailShape.EastWest, Direction(fx.World, 1, Y, 0));
        Place(fx.World, 2, Y, 0);
        Assert.Equal(RailShape.EastWest, Direction(fx.World, 2, Y, 0));
        Assert.Equal(RailShape.EastWest, Direction(fx.World, 1, Y, 0));
    }

    [Fact]
    public void A_rail_between_a_rail_to_the_south_and_one_to_the_east_curves()
    {
        var fx = new IntentTestFixture();
        Place(fx.World, 1, Y, 0);
        Place(fx.World, 0, Y, 1);

        Place(fx.World, 0, Y, 0);

        Assert.Equal(RailShape.CurvedSouthEast, Direction(fx.World, 0, Y, 0));
        Assert.Equal(RailShape.EastWest, Direction(fx.World, 1, Y, 0));
        Assert.Equal(RailShape.NorthSouth, Direction(fx.World, 0, Y, 1));
    }

    [Fact]
    public void A_powered_rail_does_not_curve()
    {
        var fx = new IntentTestFixture();
        Place(fx.World, 1, Y, 0);
        Place(fx.World, 0, Y, 1);

        Place(fx.World, 0, Y, 0, "minecraft:golden_rail");

        Assert.Equal(RailShape.EastWest, Direction(fx.World, 0, Y, 0));
    }

    [Fact]
    public void A_rail_beside_a_higher_one_rises_toward_it_and_turns_it()
    {
        var fx = new IntentTestFixture();
        fx.World.SetBlock(1, Y, 0, Blocks.Stone);
        Place(fx.World, 1, Y + 1, 0);

        Place(fx.World, 0, Y, 0);

        Assert.Equal(RailShape.AscendingEast, Direction(fx.World, 0, Y, 0));
        Assert.Equal(RailShape.EastWest, Direction(fx.World, 1, Y + 1, 0));
    }

    [Fact]
    public void A_rail_joined_at_both_ends_is_left_alone()
    {
        var fx = new IntentTestFixture();
        Place(fx.World, 0, Y, 0);
        Place(fx.World, 1, Y, 0);
        Place(fx.World, 2, Y, 0);

        Place(fx.World, 1, Y, 1);

        Assert.Equal(RailShape.EastWest, Direction(fx.World, 1, Y, 0));
        Assert.Equal(RailShape.NorthSouth, Direction(fx.World, 1, Y, 1));
    }
}

/// <summary>ADR §405: a minecart moves along rails as Falcon's MinecartActor, and a minecart item puts one on a rail.</summary>
public sealed class MinecartOnRailTests
{
    private static readonly int Y = (int)Blocks.FlatSpawnY;

    private sealed class Cart(World.World world, float x, float y, float z, float vx = 0f, float vz = 0f)
    {
        public Position Position = new() { X = x, Y = y, Z = z };
        public Velocity Velocity = new() { X = vx, Z = vz };
        private bool _onGround;

        public void Tick(int ticks = 1, MinecartRails.Drive drive = default)
        {
            for (var i = 0; i < ticks; i++) MinecartRails.Step(world, ref Position, ref Velocity, ref _onGround, drive);
        }

        public float Speed => MathF.Sqrt(Velocity.X * Velocity.X + Velocity.Z * Velocity.Z);
    }

    private static void Line(World.World world, int fromX, int toX, int y, int z, int direction = RailShape.EastWest, string name = "minecraft:rail")
    {
        for (var x = fromX; x <= toX; x++) world.SetBlock(x, y, z, RailTests.Rail(name, direction));
    }

    [Fact]
    public void A_pushed_minecart_runs_along_a_straight_rail_and_slows_as_an_empty_one()
    {
        var fx = new IntentTestFixture();
        Line(fx.World, 0, 12, Y, 0);
        var cart = new Cart(fx.World, 0.5f, Y + 0.0625f, 0.7f, vx: 0.3f);

        cart.Tick();
        Assert.Equal(0.5f, cart.Position.Z, 3); // snapped onto the rail
        Assert.Equal(Y, cart.Position.Y, 2);
        Assert.Equal(0.3f * MinecartRails.EmptySlowdown, cart.Velocity.X, 3);

        cart.Tick(10);
        Assert.True(cart.Position.X > 3f);
        Assert.Equal(Y, cart.Position.Y, 2);
        Assert.InRange(cart.Velocity.X, 0.15f, 0.25f);
    }

    [Fact]
    public void A_minecart_follows_a_curve()
    {
        var fx = new IntentTestFixture();
        Line(fx.World, 0, 2, Y, 0);
        fx.World.SetBlock(3, Y, 0, RailTests.Rail(direction: RailShape.CurvedSouthWest));
        for (var z = 1; z <= 6; z++) fx.World.SetBlock(3, Y, z, RailTests.Rail(direction: RailShape.NorthSouth));
        var cart = new Cart(fx.World, 0.5f, Y, 0.5f, vx: 0.35f);

        cart.Tick(40);

        Assert.Equal(3.5f, cart.Position.X, 2);
        Assert.True(cart.Position.Z > 2f);
    }

    [Fact]
    public void A_minecart_climbs_a_slope_and_rolls_back_down_faster()
    {
        var fx = new IntentTestFixture();
        Line(fx.World, -6, 0, Y, 0);
        fx.World.SetBlock(1, Y, 0, RailTests.Rail(direction: RailShape.AscendingEast));
        fx.World.SetBlock(2, Y, 0, Blocks.Stone);
        Line(fx.World, 2, 2, Y + 1, 0);
        var cart = new Cart(fx.World, 0.5f, Y, 0.5f, vx: 0.4f);

        var highest = 0f;
        for (var i = 0; i < 6; i++)
        {
            cart.Tick();
            highest = MathF.Max(highest, cart.Position.Y);
        }

        Assert.True(highest > Y + 0.5f);
        var downhill = new Cart(fx.World, 2.5f, Y + 1f, 0.5f, vx: -0.3f);
        downhill.Tick(5);
        Assert.True(downhill.Position.Y < Y + 0.5f);
        Assert.True(downhill.Speed > 0.3f * MathF.Pow(MinecartRails.EmptySlowdown, 5));
    }

    [Fact]
    public void An_unpowered_golden_rail_brakes_a_minecart_to_a_stop()
    {
        var fx = new IntentTestFixture();
        Line(fx.World, 0, 12, Y, 0, name: "minecraft:golden_rail");
        var cart = new Cart(fx.World, 0.5f, Y, 0.5f, vx: 0.4f);

        cart.Tick(8);

        Assert.Equal(0f, cart.Speed);
    }

    [Fact]
    public void A_powered_golden_rail_boosts_a_moving_minecart()
    {
        var fx = new IntentTestFixture();
        var powered = RailTests.Rail("minecraft:golden_rail", RailShape.EastWest);
        Assert.True(Blocks.Catalog.States.TrySet(ref powered, StateKeys.RailData, true));
        for (var x = 0; x <= 12; x++) fx.World.SetBlock(x, Y, 0, powered);
        var cart = new Cart(fx.World, 0.5f, Y, 0.5f, vx: 0.1f);

        cart.Tick(5);

        Assert.True(cart.Velocity.X > 0.1f);
    }

    [Fact]
    public void A_rider_walking_forward_starts_a_stopped_minecart_and_otherwise_steers_nothing()
    {
        var fx = new IntentTestFixture();
        Line(fx.World, -10, 10, Y, 0);
        var idle = new Cart(fx.World, 0.5f, Y, 0.5f);
        idle.Tick(3, new MinecartRails.Drive(Ridden: true, RiderForward: 0f, RiderYaw: -90f));
        Assert.Equal(0f, idle.Speed);

        var pushed = new Cart(fx.World, 0.5f, Y, 0.5f);
        pushed.Tick(1, new MinecartRails.Drive(Ridden: true, RiderForward: 1f, RiderYaw: -90f)); // yaw -90 faces +X
        Assert.True(pushed.Velocity.X > 0f);
    }

    [Fact]
    public void Off_a_rail_a_minecart_falls_and_drags_on_the_ground()
    {
        var fx = new IntentTestFixture();
        var cart = new Cart(fx.World, 0.5f, Y + 3f, 0.5f, vx: 0.3f);

        cart.Tick(30);

        Assert.Equal(Y, cart.Position.Y, 2);
        Assert.True(cart.Speed < 0.01f);
    }

    [Fact]
    public void A_minecart_item_used_on_a_rail_puts_a_minecart_on_it_and_is_spent()
    {
        var fx = new IntentTestFixture();
        fx.World.SetBlock(1, Y, 0, RailTests.Rail());
        var stores = new EntityRuntime();
        var damage = new DamageDispatch();
        var bodies = new Zenith.Gameplay.Survival.LivingBodies(fx.Players, stores, damage);
        var projectiles = new ProjectileSystem(fx.World, fx.Players, stores, damage, new PlayerSpatialIndex(), new Random(1), bodies);
        var spawner = new MobSpawner();
        var spawned = new List<(float X, float Y, float Z)>();
        spawner.Register("minecart", (x, y, z) => spawned.Add((x, y, z)));
        var itemUse = new ItemUseSystem(fx.World, fx.Players, fx.Context.ItemPalette, fx.Context.EnvironmentPolicies, stores, projectiles,
            new TransientActorSystem(fx.Players, stores, bodies), bodies, spawner);
        var player = fx.AddInGamePlayer("rider");
        var minecart = StackId.FromItem(fx.Context.ItemPalette.Require(ItemNames.Minecart));
        Assert.True(player.Inventory.TrySet(0, minecart, 1));
        player.SelectedHotbarSlot = 0;

        Assert.True(player.Intents.SubmitItemUse(ItemUseIntent.OnBlock(0, minecart, 1, Y, 0, 1)));
        itemUse.Tick(fx.Clock, fx.Players.Online);
        spawner.Tick(fx.Clock, fx.Players.Online);

        var at = Assert.Single(spawned);
        Assert.Equal((1.5f, Y + 0.0625f, 0.5f), at);
        Assert.True(player.Inventory.Get(0).IsEmpty);
    }
}
