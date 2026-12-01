namespace Zenith.World;

/// <summary>Redstone dust (ADR §407): it lies on a solid block; its <c>redstone_signal</c> belongs to the circuit, not to its shape.</summary>
sealed class WireShape : BlockShape
{
    public override IReadOnlyList<StateKey> RequiredKeys => [StateKeys.RedstoneSignal];

    public override bool CanExist(World world, int x, int y, int z, int runtimeId) => IsSolid(world.GetBlock(x, y - 1, z));
}

/// <summary>
/// A lever or a button (ADR §407): mounted on the clicked face of a solid block, facing out of it, as the torch is. A lever on a floor or
/// a ceiling lies along the axis the player looks. A click toggles a lever's <c>open_bit</c> and presses a button
/// (<c>button_pressed_bit</c>); the circuit lets a button go again.
/// </summary>
sealed class AttachedShape : BlockShape
{
    public override bool IsInteractive => true;

    private static bool IsLever(int runtimeId) => States.TryGet(runtimeId, StateKeys.LeverDirection, out LeverDirection _);

    public override bool TryResolve(ref int runtimeId, in PlaceContext context)
    {
        if (IsLever(runtimeId))
        {
            var alongX = context.Look is Cardinal.East or Cardinal.West;
            var direction = context.Face switch
            {
                Face.Up => alongX ? LeverDirection.UpEastWest : LeverDirection.UpNorthSouth,
                Face.Down => alongX ? LeverDirection.DownEastWest : LeverDirection.DownNorthSouth,
                Face.North => LeverDirection.North,
                Face.South => LeverDirection.South,
                Face.West => LeverDirection.West,
                _ => LeverDirection.East,
            };
            return States.TrySet(ref runtimeId, StateKeys.LeverDirection, direction);
        }

        return States.TrySet(ref runtimeId, StateKeys.FacingDirection, (int)context.Face);
    }

    public override bool CanExist(World world, int x, int y, int z, int runtimeId)
    {
        var (dx, dy, dz) = SupportOffset(runtimeId);
        return IsSolid(world.GetBlock(x + dx, y + dy, z + dz));
    }

    public override bool TryInteract(World world, int x, int y, int z, int runtimeId, List<BlockWrite> writes)
    {
        var after = runtimeId;
        if (IsLever(runtimeId))
        {
            if (!States.TrySet(ref after, StateKeys.Open, !States.Bit(runtimeId, StateKeys.Open))) return false;
        }
        else if (States.Bit(runtimeId, StateKeys.ButtonPressed) || !States.TrySet(ref after, StateKeys.ButtonPressed, true))
            return false;

        writes.Add(new BlockWrite(x, y, z, after));
        return true;
    }

    /// <summary>The offset of the block a lever or a button is mounted on: opposite the way it faces.</summary>
    public static (int X, int Y, int Z) SupportOffset(int runtimeId)
    {
        if (States.TryGet(runtimeId, StateKeys.LeverDirection, out LeverDirection lever))
            return lever switch
            {
                LeverDirection.UpEastWest or LeverDirection.UpNorthSouth => (0, -1, 0),
                LeverDirection.DownEastWest or LeverDirection.DownNorthSouth => (0, 1, 0),
                LeverDirection.North => (0, 0, 1),
                LeverDirection.South => (0, 0, -1),
                LeverDirection.West => (1, 0, 0),
                _ => (-1, 0, 0),
            };

        return (Face)States.Int(runtimeId, StateKeys.FacingDirection) switch
        {
            Face.Down => (0, 1, 0),
            Face.Up => (0, -1, 0),
            Face.North => (0, 0, 1),
            Face.South => (0, 0, -1),
            Face.West => (1, 0, 0),
            _ => (-1, 0, 0),
        };
    }
}
