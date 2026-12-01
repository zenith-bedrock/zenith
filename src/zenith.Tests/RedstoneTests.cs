using Xunit;
using Zenith.Gameplay.Policy;
using Zenith.Gameplay.WorldInteraction;
using Zenith.Gameplay.WorldInteraction.Redstone;
using Zenith.World;

namespace Zenith.Tests;

/// <summary>ADR §407: power sources, dust, the torch, and the lamp, doors and rails it drives, evaluated every second tick.</summary>
public sealed class RedstoneTests
{
    private static readonly int Y = (int)Blocks.FlatSpawnY;

    private sealed class Rig
    {
        public IntentTestFixture Fx { get; } = new();
        public RedstoneSystem System { get; }

        public Rig(EnvironmentChangePolicies? policies = null) =>
            System = new RedstoneSystem(Fx.World, new BlockUpdateSystem(Fx.World, Fx.Players, Fx.Context.EnvironmentPolicies),
                policies ?? new EnvironmentChangePolicies());

        public void Set(int x, int y, int z, int id)
        {
            Fx.World.SetBlock(x, y, z, id);
            System.Learn((x, y, z), Fx.Clock.CurrentTick);
        }

        /// <summary>Runs <paramref name="ticks"/> game ticks; each changed cell is learnt as the block-update step would hand it over.</summary>
        public void Tick(int ticks = 4)
        {
            for (var i = 0; i < ticks; i++)
            {
                Fx.Clock.Advance();
                System.Tick(Fx.Clock, Fx.Players.Online);
                foreach (var cell in System.Components.ToArray()) System.Learn(cell, Fx.Clock.CurrentTick);
            }
        }

        public string Name(int x, int y, int z) => Blocks.Catalog.States.FamilyOf(Fx.World.GetBlock(x, y, z))!.Name;
    }

    private static int Id(string name, Func<int, int>? configure = null)
    {
        Assert.True(Blocks.TryGetDefaultRuntimeId(name, out var id));
        return configure is null ? id : configure(id);
    }

    private static int With(int id, BitKey key, bool value)
    {
        Assert.True(Blocks.Catalog.States.TrySet(ref id, key, value));
        return id;
    }

    private static int Lever(bool on, LeverDirection direction = LeverDirection.UpNorthSouth) => Id("minecraft:lever", id =>
    {
        Assert.True(Blocks.Catalog.States.TrySet(ref id, StateKeys.LeverDirection, direction));
        return With(id, StateKeys.Open, on);
    });

    [Fact]
    public void A_lever_lights_a_lamp_beside_it_and_puts_it_out_again()
    {
        var rig = new Rig();
        rig.Set(1, Y, 0, Id("minecraft:redstone_lamp"));
        rig.Set(0, Y, 0, Lever(on: true));
        rig.Tick();
        Assert.Equal("minecraft:lit_redstone_lamp", rig.Name(1, Y, 0));

        rig.Set(0, Y, 0, Lever(on: false));
        rig.Tick();
        Assert.Equal("minecraft:redstone_lamp", rig.Name(1, Y, 0));
    }

    private sealed class DeniesRedstone : IEnvironmentChangePolicy
    {
        public PolicyDecision Evaluate(in EnvironmentChangeProposal proposal) =>
            proposal.Cause == EnvironmentCause.Redstone ? PolicyDecision.Deny("protected") : PolicyDecision.Allow;
    }

    [Fact]
    public void A_policy_that_denies_redstone_keeps_the_lamp_as_it_was()
    {
        var policies = new EnvironmentChangePolicies();
        policies.Register(new DeniesRedstone());
        var rig = new Rig(policies);
        rig.Set(1, Y, 0, Id("minecraft:redstone_lamp"));
        rig.Set(0, Y, 0, Lever(on: true));
        rig.Tick();

        Assert.Equal("minecraft:redstone_lamp", rig.Name(1, Y, 0));
    }

    [Fact]
    public void Dust_carries_a_redstone_blocks_power_one_less_a_block()
    {
        var rig = new Rig();
        rig.Set(-1, Y, 0, Id("minecraft:redstone_block"));
        for (var x = 0; x < 17; x++) rig.Set(x, Y, 0, Id("minecraft:redstone_wire"));
        rig.Tick();

        Assert.Equal(15, rig.System.Circuit.DustLevel((0, Y, 0)));
        Assert.Equal(1, rig.System.Circuit.DustLevel((14, Y, 0)));
        Assert.Equal(0, rig.System.Circuit.DustLevel((15, Y, 0)));
        Assert.Equal(15, Blocks.Catalog.States.Int(rig.Fx.World.GetBlock(0, Y, 0), StateKeys.RedstoneSignal));
    }

    [Fact]
    public void Dust_powers_the_lamp_it_points_into_and_not_one_beside_its_line()
    {
        var rig = new Rig();
        rig.Set(-1, Y, 0, Id("minecraft:redstone_block"));
        for (var x = 0; x < 3; x++) rig.Set(x, Y, 0, Id("minecraft:redstone_wire"));
        rig.Set(3, Y, 0, Id("minecraft:redstone_lamp"));
        rig.Set(1, Y, 1, Id("minecraft:redstone_lamp"));
        rig.Tick();

        Assert.Equal("minecraft:lit_redstone_lamp", rig.Name(3, Y, 0));
        Assert.Equal("minecraft:redstone_lamp", rig.Name(1, Y, 1));
    }

    [Fact]
    public void A_torch_goes_out_when_its_block_is_powered_and_lights_a_lamp_while_lit()
    {
        var rig = new Rig();
        rig.Fx.World.SetBlock(0, Y, 0, Blocks.Stone);
        rig.Set(0, Y + 1, 0, Id("minecraft:redstone_torch", id =>
        {
            Assert.True(Blocks.Catalog.States.TrySet(ref id, StateKeys.TorchFacing, TorchFacing.Top));
            return id;
        }));
        rig.Set(1, Y + 1, 0, Id("minecraft:redstone_lamp"));
        rig.Tick();
        Assert.Equal("minecraft:lit_redstone_lamp", rig.Name(1, Y + 1, 0));

        rig.Set(-1, Y, 0, Lever(on: true, LeverDirection.West)); // on the stone's west face
        rig.Tick();
        Assert.Equal("minecraft:unlit_redstone_torch", rig.Name(0, Y + 1, 0));
        Assert.Equal(TorchFacing.Top, Blocks.Catalog.States.TryGet(rig.Fx.World.GetBlock(0, Y + 1, 0), StateKeys.TorchFacing, out TorchFacing f) ? f : TorchFacing.Unknown);
        Assert.Equal("minecraft:redstone_lamp", rig.Name(1, Y + 1, 0));
    }

    [Fact]
    public void A_pressed_stone_button_lets_go_after_twenty_ticks()
    {
        var rig = new Rig();
        var button = Id("minecraft:stone_button", id =>
        {
            Assert.True(Blocks.Catalog.States.TrySet(ref id, StateKeys.FacingDirection, (int)Face.Up));
            return With(id, StateKeys.ButtonPressed, true);
        });
        rig.Set(0, Y, 0, button);
        rig.Set(1, Y, 0, Id("minecraft:redstone_lamp"));
        rig.Tick(2);
        Assert.Equal("minecraft:lit_redstone_lamp", rig.Name(1, Y, 0));

        rig.Tick(RedstoneSystem.StoneButtonTicks);

        Assert.False(Blocks.Catalog.States.Bit(rig.Fx.World.GetBlock(0, Y, 0), StateKeys.ButtonPressed));
        Assert.Equal("minecraft:redstone_lamp", rig.Name(1, Y, 0));
    }

    [Fact]
    public void A_powered_golden_rail_sets_its_power_bit()
    {
        var rig = new Rig();
        rig.Set(0, Y, 0, Id("minecraft:golden_rail"));
        rig.Set(0, Y, 1, Id("minecraft:redstone_block"));
        rig.Tick();

        Assert.True(Blocks.Catalog.States.Bit(rig.Fx.World.GetBlock(0, Y, 0), StateKeys.RailData));
    }

    [Fact]
    public void A_trapdoor_opens_and_closes_with_its_power_and_otherwise_keeps_its_state()
    {
        var rig = new Rig();
        rig.Set(0, Y, 0, Id("minecraft:trapdoor"));
        rig.Set(1, Y, 0, Lever(on: false));
        rig.Tick();
        Assert.False(Blocks.Catalog.States.Bit(rig.Fx.World.GetBlock(0, Y, 0), StateKeys.Open));

        rig.Set(1, Y, 0, Lever(on: true));
        rig.Tick();
        Assert.True(Blocks.Catalog.States.Bit(rig.Fx.World.GetBlock(0, Y, 0), StateKeys.Open));

        rig.Set(1, Y, 0, Lever(on: false));
        rig.Tick();
        Assert.False(Blocks.Catalog.States.Bit(rig.Fx.World.GetBlock(0, Y, 0), StateKeys.Open));

        rig.Set(0, Y, 0, With(rig.Fx.World.GetBlock(0, Y, 0), StateKeys.Open, true)); // opened by hand
        rig.Tick();
        Assert.True(Blocks.Catalog.States.Bit(rig.Fx.World.GetBlock(0, Y, 0), StateKeys.Open));
    }

    [Fact]
    public void Levers_and_buttons_mount_on_the_clicked_face_and_need_their_block()
    {
        var fx = new IntentTestFixture();
        Assert.True(BlockShapes.TryResolve(Id("minecraft:lever"), (byte)Face.North, 0.5f, 0f, out var lever));
        Assert.True(Blocks.Catalog.States.TryGet(lever, StateKeys.LeverDirection, out LeverDirection direction));
        Assert.Equal(LeverDirection.North, direction);
        fx.World.SetBlock(0, Y, 1, Blocks.Stone);
        Assert.True(BlockShapes.CanExist(fx.World, 0, Y, 0, lever));
        Assert.False(BlockShapes.CanExist(fx.World, 5, Y + 3, 5, lever));

        Assert.True(BlockShapes.TryResolve(Id("minecraft:stone_button"), (byte)Face.Up, 0.5f, 0f, out var button));
        Assert.Equal((int)Face.Up, Blocks.Catalog.States.Int(button, StateKeys.FacingDirection));
        Assert.True(BlockShapes.CanExist(fx.World, 0, Y, 0, button));
        Assert.True(BlockShapes.IsInteractive(button));
        Assert.True(BlockShapes.CanExist(fx.World, 0, Y, 0, Id("minecraft:redstone_wire")));
        Assert.False(Blocks.BlocksMovement(Id("minecraft:redstone_wire")));
    }
}
