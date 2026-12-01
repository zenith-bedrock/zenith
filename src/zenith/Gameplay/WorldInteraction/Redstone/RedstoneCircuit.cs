using Zenith.World;

namespace Zenith.Gameplay.WorldInteraction.Redstone;

/// <summary>What a redstone-relevant block is to the circuit (ADR §407).</summary>
enum CircuitRole : byte
{
    None,
    /// <summary>Always on: the redstone block.</summary>
    Block,
    /// <summary>On while its <c>open_bit</c> is set.</summary>
    Lever,
    /// <summary>On while its <c>button_pressed_bit</c> is set.</summary>
    Button,
    /// <summary>On while lit; goes out one evaluation after the block it hangs on is powered.</summary>
    Torch,
    Dust,
    Lamp,
    /// <summary>Doors, trapdoors and fence gates: open while powered, toggled on a change of power.</summary>
    Openable,
    /// <summary>The golden and activator rails: <c>rail_data_bit</c> follows their power.</summary>
    PoweredRail,
}

/// <summary>
/// One evaluation of the circuit (ADR §407), over the components the system knows. Like BDS's <c>CircuitSystem::evaluate</c>, producers are
/// decided first from what the previous evaluation left (a torch reads the power its block had then, so each torch delays by one
/// evaluation), then dust carries their power, losing one a block, and the consumers read the result. Power rules, as BDS and Falcon's
/// <c>RedstoneConductivity</c>:
/// <list type="bullet">
/// <item>a redstone block, an on lever or button and a lit torch power every component beside them (a torch not the block it hangs on);</item>
/// <item>a lever or button strongly powers the block it is mounted on, and a lit torch the block above it; a strongly powered block powers
/// every component beside it, dust included;</item>
/// <item>dust weakly powers the block under it and the blocks it points into; a weakly powered block powers the consumers and torches beside
/// it, not dust. Dust points along its connections (to dust beside it, up or down a step, and to power components); dust joined on one side
/// also points the other way, and dust joined on none points every way.</item>
/// </list>
/// Pure: it reads the world and reports the writes; the system commits them.
/// </summary>
sealed class RedstoneCircuit(World.World world)
{
    public const int MaxSignal = 15;

    private static readonly (int X, int Z)[] Horizontal = [(0, -1), (1, 0), (0, 1), (-1, 0)];
    private static readonly (int X, int Y, int Z)[] Neighbours = [(0, -1, 0), (0, 1, 0), (0, 0, -1), (0, 0, 1), (-1, 0, 0), (1, 0, 0)];

    private readonly Dictionary<(int X, int Y, int Z), int> _dust = [];
    private readonly HashSet<(int X, int Y, int Z)> _strong = [];
    private readonly HashSet<(int X, int Y, int Z)> _weak = [];

    public static CircuitRole RoleOf(int runtimeId)
    {
        var states = Blocks.Catalog.States;
        var name = states.FamilyOf(runtimeId)?.Name;
        if (name is null) return CircuitRole.None;
        switch (name)
        {
            case "minecraft:redstone_block": return CircuitRole.Block;
            case "minecraft:lever": return CircuitRole.Lever;
            case "minecraft:redstone_torch" or "minecraft:unlit_redstone_torch": return CircuitRole.Torch;
            case "minecraft:redstone_wire": return CircuitRole.Dust;
            case "minecraft:redstone_lamp" or "minecraft:lit_redstone_lamp": return CircuitRole.Lamp;
            case "minecraft:golden_rail" or "minecraft:activator_rail": return CircuitRole.PoweredRail;
        }
        var kind = Blocks.Catalog.KindOf(runtimeId);
        if (kind == BlockKind.Attached) return CircuitRole.Button;
        return kind is BlockKind.Door or BlockKind.Trapdoor or BlockKind.FenceGate ? CircuitRole.Openable : CircuitRole.None;
    }

    /// <summary>Whether a component at a cell is on, as a producer: what it gives every component beside it.</summary>
    private static bool Emits(int runtimeId, CircuitRole role) => role switch
    {
        CircuitRole.Block => true,
        CircuitRole.Lever => Blocks.Catalog.States.Bit(runtimeId, StateKeys.Open),
        CircuitRole.Button => Blocks.Catalog.States.Bit(runtimeId, StateKeys.ButtonPressed),
        CircuitRole.Torch => Blocks.Catalog.States.FamilyOf(runtimeId)?.Name == "minecraft:redstone_torch",
        _ => false,
    };

    /// <summary>
    /// Evaluates the components at <paramref name="cells"/> and adds the block writes the new power implies to <paramref name="writes"/>.
    /// <paramref name="openablePowered"/> remembers which openables were powered, so a door changes only when its power does.
    /// </summary>
    public void Evaluate(IReadOnlyCollection<(int X, int Y, int Z)> cells, Dictionary<(int X, int Y, int Z), bool> openablePowered,
        List<BlockWrite> writes)
    {
        _dust.Clear();
        _strong.Clear();
        _weak.Clear();

        // 1. Producers, from the world as the last evaluation left it. A torch reads its block's power before this evaluation changes it.
        var torches = new List<((int X, int Y, int Z) Cell, int Id, bool Lit)>();
        foreach (var cell in cells)
        {
            var id = world.GetBlock(cell.X, cell.Y, cell.Z);
            var role = RoleOf(id);
            if (role == CircuitRole.Torch)
                torches.Add((cell, id, !IsBlockPoweredNow(Offset(cell, TorchSupport(id)))));
            if (!Emits(id, role)) continue;
            if (role is CircuitRole.Lever or CircuitRole.Button) PowerBlock(_strong, Offset(cell, AttachedShape.SupportOffset(id)));
            if (role == CircuitRole.Torch) PowerBlock(_strong, (cell.X, cell.Y + 1, cell.Z));
        }

        // 2. Dust: sources beside it at 15, then one less a block along the dust.
        var queue = new Queue<(int X, int Y, int Z)>();
        foreach (var cell in cells)
        {
            if (RoleOf(world.GetBlock(cell.X, cell.Y, cell.Z)) != CircuitRole.Dust) continue;
            var source = PoweredBeside(cell, dust: true) ? MaxSignal : 0;
            _dust[cell] = source;
            if (source > 0) queue.Enqueue(cell);
        }
        while (queue.Count > 0)
        {
            var cell = queue.Dequeue();
            var next = _dust[cell] - 1;
            if (next <= 0) continue;
            foreach (var other in ConnectedDust(cell))
            {
                if (!_dust.TryGetValue(other, out var level) || level >= next) continue;
                _dust[other] = next;
                queue.Enqueue(other);
            }
        }
        foreach (var (cell, level) in _dust)
        {
            if (level <= 0) continue;
            PowerBlock(_weak, (cell.X, cell.Y - 1, cell.Z));
            foreach (var (dx, dz) in PointsInto(cell)) PowerBlock(_weak, (cell.X + dx, cell.Y, cell.Z + dz));
        }

        // 3. The writes: dust levels, torches, lamps, openables and rails.
        foreach (var (cell, level) in _dust)
        {
            var id = world.GetBlock(cell.X, cell.Y, cell.Z);
            var after = id;
            if (Blocks.Catalog.States.TrySet(ref after, StateKeys.RedstoneSignal, level) && after != id) writes.Add(new BlockWrite(cell.X, cell.Y, cell.Z, after));
        }
        foreach (var (cell, id, lit) in torches)
            Swap(cell, id, lit ? "minecraft:redstone_torch" : "minecraft:unlit_redstone_torch", writes, keep: StateKeys.TorchFacing);

        foreach (var cell in cells)
        {
            var id = world.GetBlock(cell.X, cell.Y, cell.Z);
            switch (RoleOf(id))
            {
                case CircuitRole.Lamp:
                    Swap(cell, id, IsConsumerPowered(cell) ? "minecraft:lit_redstone_lamp" : "minecraft:redstone_lamp", writes, keep: null);
                    break;
                case CircuitRole.PoweredRail:
                    var rail = id;
                    if (Blocks.Catalog.States.TrySet(ref rail, StateKeys.RailData, IsConsumerPowered(cell)) && rail != id)
                        writes.Add(new BlockWrite(cell.X, cell.Y, cell.Z, rail));
                    break;
                case CircuitRole.Openable:
                    var powered = IsConsumerPowered(cell) || IsOtherDoorHalfPowered(cell, id);
                    // A newly known openable keeps the state it has: only a change of power moves it.
                    if (!openablePowered.TryGetValue(cell, out var was) || was == powered)
                    {
                        openablePowered[cell] = powered;
                        break;
                    }
                    openablePowered[cell] = powered;
                    var opened = id;
                    if (Blocks.Catalog.States.TrySet(ref opened, StateKeys.Open, powered) && opened != id)
                        writes.Add(new BlockWrite(cell.X, cell.Y, cell.Z, opened));
                    break;
            }
        }
    }

    /// <summary>Only a solid block is powered as a block: dust, air and the components themselves are not.</summary>
    private void PowerBlock(HashSet<(int X, int Y, int Z)> set, (int X, int Y, int Z) cell)
    {
        var id = world.GetBlock(cell.X, cell.Y, cell.Z);
        if (Blocks.BlocksMovement(id) && RoleOf(id) != CircuitRole.Block) set.Add(cell);
    }

    /// <summary>The power level of dust at a cell after the last evaluation, -1 when it is not dust.</summary>
    public int DustLevel((int X, int Y, int Z) cell) => _dust.TryGetValue(cell, out var level) ? level : -1;

    private void Swap((int X, int Y, int Z) cell, int id, string name, List<BlockWrite> writes, StateKey? keep)
    {
        if (Blocks.Catalog.States.FamilyOf(id)?.Name == name || !Blocks.TryGetDefaultRuntimeId(name, out var swapped)) return;
        if (keep is EnumKey<TorchFacing> facing && Blocks.Catalog.States.TryGet(id, facing, out TorchFacing value))
            _ = Blocks.Catalog.States.TrySet(ref swapped, facing, value);
        writes.Add(new BlockWrite(cell.X, cell.Y, cell.Z, swapped));
    }

    /// <summary>A door's halves open together: either half's power opens both.</summary>
    private bool IsOtherDoorHalfPowered((int X, int Y, int Z) cell, int id)
    {
        if (Blocks.Catalog.KindOf(id) != BlockKind.Door) return false;
        var other = Blocks.Catalog.States.Bit(id, StateKeys.UpperBlock) ? (cell.X, cell.Y - 1, cell.Z) : (cell.X, cell.Y + 1, cell.Z);
        return IsConsumerPowered(other);
    }

    /// <summary>A consumer is powered by a producer beside it, a powered block beside it, or dust above it or pointing into it.</summary>
    private bool IsConsumerPowered((int X, int Y, int Z) cell)
    {
        if (PoweredBeside(cell, dust: false)) return true;
        if (_dust.TryGetValue((cell.X, cell.Y + 1, cell.Z), out var above) && above > 0) return true;
        foreach (var (dx, dz) in Horizontal)
        {
            var from = (cell.X - dx, cell.Y, cell.Z - dz);
            if (_dust.TryGetValue(from, out var level) && level > 0 && PointsInto(from).Contains((dx, dz))) return true;
        }
        return false;
    }

    /// <summary>
    /// Something beside the cell gives it power: a producer that is on, or a strongly powered block; for anything but dust, a weakly powered
    /// block too.
    /// </summary>
    private bool PoweredBeside((int X, int Y, int Z) cell, bool dust)
    {
        foreach (var (dx, dy, dz) in Neighbours)
        {
            var next = (cell.X + dx, cell.Y + dy, cell.Z + dz);
            var id = world.GetBlock(next.Item1, next.Item2, next.Item3);
            var role = RoleOf(id);
            // A torch does not power the block it hangs on, nor what sits in that block's place.
            if (role == CircuitRole.Torch && Offset(next, TorchSupport(id)) == cell) continue;
            if (Emits(id, role)) return true;
            if (_strong.Contains(next)) return true;
            if (!dust && _weak.Contains(next)) return true;
        }
        return false;
    }

    /// <summary>Whether the block at a cell is powered right now, before this evaluation (a torch's input).</summary>
    private bool IsBlockPoweredNow((int X, int Y, int Z) cell)
    {
        // A torch on a redstone block is always out.
        if (RoleOf(world.GetBlock(cell.X, cell.Y, cell.Z)) == CircuitRole.Block) return true;
        foreach (var (dx, dy, dz) in Neighbours)
        {
            var next = (cell.X + dx, cell.Y + dy, cell.Z + dz);
            var id = world.GetBlock(next.Item1, next.Item2, next.Item3);
            var role = RoleOf(id);
            switch (role)
            {
                case CircuitRole.Lever or CircuitRole.Button when Emits(id, role) && Offset(next, AttachedShape.SupportOffset(id)) == cell:
                case CircuitRole.Torch when dy == -1 && Emits(id, role):
                    return true;
                case CircuitRole.Dust when Blocks.Catalog.States.Int(id, StateKeys.RedstoneSignal) > 0 &&
                                           (dy == 1 || PointsInto(next).Contains((-dx, -dz))):
                    return true;
            }
        }
        return false;
    }

    private static (int X, int Y, int Z) TorchSupport(int id) =>
        Blocks.Catalog.States.TryGet(id, StateKeys.TorchFacing, out TorchFacing facing)
            ? facing switch
            {
                TorchFacing.North => (0, 0, 1),
                TorchFacing.South => (0, 0, -1),
                TorchFacing.West => (1, 0, 0),
                TorchFacing.East => (-1, 0, 0),
                _ => (0, -1, 0),
            }
            : (0, -1, 0);

    private static (int X, int Y, int Z) Offset((int X, int Y, int Z) cell, (int X, int Y, int Z) by) =>
        (cell.X + by.X, cell.Y + by.Y, cell.Z + by.Z);

    /// <summary>Dust joined to this one: beside it, a step up (when nothing solid is above this dust) or a step down (when the side is open).</summary>
    private IEnumerable<(int X, int Y, int Z)> ConnectedDust((int X, int Y, int Z) cell)
    {
        var roofed = Blocks.BlocksMovement(world.GetBlock(cell.X, cell.Y + 1, cell.Z));
        foreach (var (dx, dz) in Horizontal)
        {
            var side = (cell.X + dx, cell.Y, cell.Z + dz);
            if (IsDust(side)) yield return side;
            var sideSolid = Blocks.BlocksMovement(world.GetBlock(side.Item1, side.Item2, side.Item3));
            if (sideSolid && !roofed && IsDust((side.Item1, cell.Y + 1, side.Item3))) yield return (side.Item1, cell.Y + 1, side.Item3);
            if (!sideSolid && IsDust((side.Item1, cell.Y - 1, side.Item3))) yield return (side.Item1, cell.Y - 1, side.Item3);
        }
    }

    private bool IsDust((int X, int Y, int Z) cell) => RoleOf(world.GetBlock(cell.X, cell.Y, cell.Z)) == CircuitRole.Dust;

    /// <summary>The sides dust points into: its connections (dust and power components), the far side of a single one, or every side.</summary>
    private List<(int X, int Z)> PointsInto((int X, int Y, int Z) cell)
    {
        var joined = new List<(int X, int Z)>(4);
        foreach (var (dx, dz) in Horizontal)
        {
            var side = (cell.X + dx, cell.Y, cell.Z + dz);
            var role = RoleOf(world.GetBlock(side.Item1, side.Item2, side.Item3));
            if (role is CircuitRole.Dust or CircuitRole.Block or CircuitRole.Lever or CircuitRole.Button or CircuitRole.Torch ||
                IsDust((side.Item1, cell.Y + 1, side.Item3)) || IsDust((side.Item1, cell.Y - 1, side.Item3)))
                joined.Add((dx, dz));
        }
        if (joined.Count == 0) return [.. Horizontal];
        if (joined.Count == 1) joined.Add((-joined[0].X, -joined[0].Z));
        return joined;
    }
}
