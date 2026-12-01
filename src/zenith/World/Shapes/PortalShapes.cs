namespace Zenith.World;

/// <summary>
/// A nether portal block (ADR §303): it stands while there is portal or obsidian above, below and on both sides along its axis, as the
/// game's portal does (Falcon's <c>PortalBlock::canSurvive</c>). Breaking any block of the frame takes the portal down through the
/// block updates, one cell at a time.
/// </summary>
sealed class NetherPortalShape : BlockShape
{
    public override IReadOnlyList<StateKey> RequiredKeys => [StateKeys.PortalAxis];

    public override bool CanExist(World world, int x, int y, int z, int runtimeId)
    {
        var alongX = Blocks.PortalAxisOf(runtimeId) != PortalAxis.Z;
        return Holds(world, x, y - 1, z) && Holds(world, x, y + 1, z) &&
               (alongX
                   ? Holds(world, x - 1, y, z) && Holds(world, x + 1, y, z)
                   : Holds(world, x, y, z - 1) && Holds(world, x, y, z + 1));
    }

    private static bool Holds(World world, int x, int y, int z)
    {
        var block = world.GetBlock(x, y, z);
        return block == Blocks.Obsidian || Blocks.IsNetherPortal(block);
    }
}
