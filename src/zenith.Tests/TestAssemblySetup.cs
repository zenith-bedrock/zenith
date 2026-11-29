using System.Runtime.CompilerServices;

namespace Zenith.Tests;

/// <summary>
/// Process-wide test setup. Saved item stacks are resolved by name against <c>ItemPalette.Current</c> (ADR §185), which the server sets
/// at boot; tests that read or write saved data without a fixture get the embedded palette here, explicitly and once, so the outcome
/// does not depend on which test class happens to run first.
/// </summary>
internal static class TestAssemblySetup
{
    [ModuleInitializer]
    internal static void LoadItemPalette() => Zenith.World.ItemPalette.EnsureLoaded();
}
