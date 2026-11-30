using Zenith.Logging;
using Zenith.Server.Composition;
using Zenith.World;
using Xunit;

namespace Zenith.Tests;

public sealed class ServerResourcesTests
{
    [Fact]
    public void Prepared_catalogs_resolve_real_gameplay_data_without_a_world_or_tick()
    {
        var resources = ServerResources.Load(new NullLogger());
        Assert.Equal(resources.Blocks.Require("minecraft:stone"), Blocks.Stone);
        Assert.Equal(StackId.FromItem(resources.Items.Require("minecraft:diamond")), BlockLoot.DropFor(Blocks.DiamondOre));
        Assert.True(resources.Creative.TryGet(Zenith.Gameplay.Inventory.CreativeCatalog.Stone, out var stone, out _));
        Assert.Equal(StackId.FromBlock(Blocks.Stone), stone);
        Assert.True(resources.Recipes.Count > 0);
    }

    /// <summary>
    /// The block tables are loaded once per process (ADR §185, §186). Loading the resources again (a test, an in-process restart) must not
    /// swap the catalog under running code: a random-tick behaviour registered before the second load still finds grass after it. Swapping
    /// it made grass stop spreading in whatever test happened to run alongside one that booted a server.
    /// </summary>
    [Fact]
    public void Loading_the_resources_again_keeps_the_block_catalog_running_code_holds()
    {
        _ = ServerResources.Load(new NullLogger());
        var palette = Blocks.Palette;
        var grassFamily = Blocks.Catalog.States.FamilyOf(Blocks.GrassBlock);
        var behaviors = Zenith.Gameplay.WorldInteraction.RandomTicks.RandomTickBehaviors.Default();

        var again = ServerResources.Load(new NullLogger());

        Assert.Same(palette, again.Blocks);
        Assert.Same(palette, Blocks.Palette);
        Assert.Same(grassFamily, Blocks.Catalog.States.FamilyOf(Blocks.GrassBlock));
        Assert.True(behaviors.TryGet(Blocks.GrassBlock, out _));
    }

    private sealed class NullLogger : ILogger
    {
        public void Debug(string message) { }
        public void Info(string message) { }
        public void Warning(string message) { }
        public void Error(string message) { }
    }
}
