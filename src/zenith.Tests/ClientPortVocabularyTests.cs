using System.Reflection;
using Xunit;
using Zenith.Gameplay.Ports;
using Zenith.Packets;
using Zenith.Protocol;

namespace Zenith.Tests;

/// <summary>ADR §196: the client ports take domain values; the protocol maps them to exactly the wire values sent before.</summary>
public class ClientPortVocabularyTests
{
    private static readonly string[] WireKnobs = ["flags", "windowType", "swingSource", "effectId"];

    [Fact]
    public void No_port_member_takes_a_wire_knob()
    {
        var ports = typeof(IClientChannel).Assembly.GetTypes()
            .Where(t => t.IsInterface && t.Namespace == "Zenith.Gameplay.Ports")
            .ToList();
        Assert.Contains(typeof(IEntityChannel), ports);

        var knobs = ports
            .SelectMany(t => t.GetMethods().SelectMany(m => m.GetParameters().Select(p => (Port: t.Name, Method: m.Name, Parameter: p.Name!))))
            .Where(x => WireKnobs.Contains(x.Parameter, StringComparer.OrdinalIgnoreCase))
            .Select(x => $"{x.Port}.{x.Method}({x.Parameter})");
        Assert.Empty(knobs);
        Assert.Null(typeof(RawActorPose).GetProperty("Flags"));
    }

    [Theory]
    [InlineData((int)WindowKind.Inventory, 0xff)]
    [InlineData((int)WindowKind.Chest, 0)]
    [InlineData((int)WindowKind.CraftingTable, 1)]
    [InlineData((int)WindowKind.BrewingStand, 4)]
    [InlineData((int)WindowKind.Furnace, 2)]
    [InlineData((int)WindowKind.BlastFurnace, 27)]
    [InlineData((int)WindowKind.Smoker, 28)]
    public void Each_window_maps_to_the_window_type_sent_before(int window, int wire) =>
        Assert.Equal((byte)wire, InventoryProtocol.WindowTypeOf((WindowKind)window));

    [Theory]
    [InlineData((int)ArmSwing.Attack, "attack")]
    [InlineData((int)ArmSwing.Mine, "mine")]
    [InlineData((int)ArmSwing.Build, "build")]
    [InlineData((int)ArmSwing.Projectile, "projectile")]
    public void Each_swing_maps_to_the_swing_source_sent_before(int swing, string wire) =>
        Assert.Equal(wire, EntityProtocol.SwingSourceOf((ArmSwing)swing));

    [Fact]
    public void Every_window_and_swing_has_a_mapping()
    {
        foreach (var window in Enum.GetValues<WindowKind>()) InventoryProtocol.WindowTypeOf(window);
        foreach (var swing in Enum.GetValues<ArmSwing>()) EntityProtocol.SwingSourceOf(swing);
        Assert.Equal(ContainerOpenPacket.WindowTypeInventory, InventoryProtocol.WindowTypeOf(WindowKind.Inventory));
    }
}
