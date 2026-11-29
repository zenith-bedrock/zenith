using System.Runtime.CompilerServices;
using Zenith.Gameplay.Inventory;
using Zenith.World;

namespace Zenith.Tests;

/// <summary>
/// Process-wide test setup. The vanilla tables are process-wide and immutable, and no lookup loads itself (ADR §185, §186): the server
/// loads them in <c>ServerResources.Load</c>. Tests that use them without booting a server get the embedded ones here, explicitly and once,
/// in the boot's order, so the outcome does not depend on which test class happens to run first.
/// </summary>
internal static class TestAssemblySetup
{
    [ModuleInitializer]
    internal static void LoadVanillaTables()
    {
        ItemPalette.EnsureLoaded();
        VanillaItems.EnsureLoaded();
        Blocks.EnsureLoadedEmbedded();
        var palette = ItemPalette.Current;
        Tools.Load(palette, VanillaItems.Current);
        ItemStackLimits.Load(palette, VanillaItems.Current);
        BlockLoot.Load(palette);
        ItemDurability.Load(palette, VanillaItems.Current);
        FurnaceFuels.SetCurrent(FurnaceFuels.LoadEmbedded(palette));
        FurnaceRecipes.SetCurrent(FurnaceRecipes.LoadEmbedded(palette));
        EnchantmentRegistry.SetCurrent(EnchantmentRegistry.Load(VanillaItems.Current));
    }
}
