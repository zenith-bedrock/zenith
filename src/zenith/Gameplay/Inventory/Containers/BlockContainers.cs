using Zenith.Player;
using Zenith.World;

namespace Zenith.Gameplay.Inventory;

/// <summary>Which blocks are containers, and the container behind a block cell (ADR §188): the one place that names container blocks.</summary>
static class BlockContainers
{
    public static bool IsContainer(int runtimeId) =>
        Blocks.IsChest(runtimeId) || Blocks.IsCraftingTable(runtimeId) || Blocks.IsBrewingStand(runtimeId) || FurnaceType.IsFurnace(runtimeId);

    /// <summary>What window a container block opens (decided when it is clicked, re-checked on the tick).</summary>
    public static OpenContainerSession.TargetKind TargetOf(int runtimeId) =>
        Blocks.IsCraftingTable(runtimeId) ? OpenContainerSession.TargetKind.CraftingTable : OpenContainerSession.TargetKind.BlockStorage;

    /// <summary>The container of the block at the cell, as it is now; false when the block is not a container.</summary>
    public static bool TryResolve(World.World world, int x, int y, int z, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out IBlockContainer? container)
    {
        var block = world.GetBlock(x, y, z);
        container = Blocks.IsChest(block) ? new ChestContainer(world, (x, y, z), ChestPairing.ViewFor(world, x, y, z))
            : Blocks.IsBrewingStand(block) ? new BrewingStandContainer(world, x, y, z)
            : Blocks.IsCraftingTable(block) ? new CraftingTableContainer(x, y, z)
            : FurnaceType.TryOf(block, out var furnace, out _) ? new FurnaceContainer(world, x, y, z, furnace)
            : null;
        return container is not null;
    }

    /// <summary>The container a block that is being broken had, resolved before the block goes (a chest's pair still stands).</summary>
    public static bool TryResolveBroken(World.World world, int x, int y, int z, int previous, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out IBlockContainer? container)
    {
        container = null;
        return IsContainer(previous) && TryResolve(world, x, y, z, out container);
    }
}
