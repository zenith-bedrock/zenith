using Zenith.Packets;
using Zenith.Player;
using Zenith.Protocol;
using Zenith.World;
using Xunit;
using Zenith.Gameplay.Inventory;
using Zenith.Gameplay.WorldInteraction;

namespace Zenith.Tests;

public class BreakDurationTests
{
    public BreakDurationTests()
    {
        Blocks.EnsureLoaded();
    }

    [Fact]
    public void Empty_hand_matches_historical_table()
    {
        Assert.Equal(0, BreakDuration.BreakTicks(Blocks.Air));
        Assert.Equal(15, BreakDuration.BreakTicks(Blocks.Dirt));
        Assert.Equal(15, BreakDuration.BreakTicks(Blocks.Sand));
        Assert.Equal(18, BreakDuration.BreakTicks(Blocks.GrassBlock));
        Assert.Equal(60, BreakDuration.BreakTicks(Blocks.OakPlanks));
        Assert.Equal(60, BreakDuration.BreakTicks(Blocks.OakLog));
        Assert.Equal(75, BreakDuration.BreakTicks(Blocks.Chest));
        Assert.Equal(150, BreakDuration.BreakTicks(Blocks.Stone));
    }

    /// <summary>
    /// Regression for ADR §137: ground-cover vegetation must have a dig profile (without one, survival cannot dig it at all). Its hardness
    /// is 0, so it breaks instantly, as in vanilla (ADR §186).
    /// </summary>
    [Fact]
    public void Ground_cover_decoration_is_diggable_by_hand()
    {
        Assert.Equal(0, BreakDuration.BreakTicks(Blocks.ShortGrass));
        Assert.Equal(0, BreakDuration.BreakTicks(Blocks.Dandelion));
        Assert.Equal(0, BreakDuration.BreakTicks(Blocks.Poppy));
    }

    /// <summary>Regression for ADR §138 — building/decoration blocks must have a dig profile.</summary>
    [Fact]
    public void Building_and_decoration_blocks_are_diggable()
    {
        Assert.Equal(0, BreakDuration.BreakTicks(Blocks.Torch));
        Assert.True(BreakDuration.BreakTicks(Blocks.OakFence) > 0);
        Assert.True(BreakDuration.BreakTicks(Blocks.StoneBricks) > 0);
        Assert.True(BreakDuration.BreakTicks(Blocks.CobblestoneWall) > 0);
        Assert.True(BreakDuration.BreakTicks(Blocks.CraftingTable) > 0);
    }

    [Fact]
    public void Wooden_shovel_on_dirt_is_faster_than_hand()
    {
        var shovel = ItemPalette.Current.Require("minecraft:wooden_shovel");
        Assert.Equal(8, BreakDuration.BreakTicks(Blocks.Dirt, StackId.FromItem(shovel)));
        Assert.Equal(8, BreakDuration.BreakTicks(Blocks.Sand, StackId.FromItem(shovel)));
    }

    [Fact]
    public void Wooden_pick_on_stone_harvests_faster()
    {
        var pick = ItemPalette.Current.Require("minecraft:wooden_pickaxe");
        Assert.Equal(23, BreakDuration.BreakTicks(Blocks.Stone, StackId.FromItem(pick)));
    }

    [Fact]
    public void Wooden_axe_on_planks_and_chest()
    {
        var axe = ItemPalette.Current.Require("minecraft:wooden_axe");
        Assert.Equal(30, BreakDuration.BreakTicks(Blocks.OakPlanks, StackId.FromItem(axe)));
        Assert.Equal(38, BreakDuration.BreakTicks(Blocks.Chest, StackId.FromItem(axe)));
    }

    [Fact]
    public void Wrong_tool_on_stone_stays_hand_slow()
    {
        var axe = ItemPalette.Current.Require("minecraft:wooden_axe");
        var shovel = ItemPalette.Current.Require("minecraft:wooden_shovel");
        Assert.Equal(150, BreakDuration.BreakTicks(Blocks.Stone, StackId.FromItem(axe)));
        Assert.Equal(150, BreakDuration.BreakTicks(Blocks.Stone, StackId.FromItem(shovel)));
    }

    [Fact]
    public void Pickaxe_on_dirt_same_as_hand()
    {
        var pick = ItemPalette.Current.Require("minecraft:iron_pickaxe");
        Assert.Equal(15, BreakDuration.BreakTicks(Blocks.Dirt, StackId.FromItem(pick)));
    }

    [Fact]
    public void Block_in_hand_same_as_empty()
    {
        Assert.Equal(150, BreakDuration.BreakTicks(Blocks.Stone, StackId.FromBlock(Blocks.Dirt)));
    }

    [Fact]
    public void Wood_pickaxe_cannot_harvest_diamond_ore_but_still_digs_faster_than_hand()
    {
        // Wood pickaxe is kind-effective (still faster than hand), but under diamond ore's iron tier tag — no drop.
        var wood = StackId.FromItem(ItemPalette.Current.Require("minecraft:wooden_pickaxe"));
        Assert.True(Blocks.TryGetDigProfile(Blocks.DiamondOre, out var profile));
        var woodTool = Tools.AsTool(ItemPalette.Current.Require("minecraft:wooden_pickaxe"));
        Assert.False(BreakDuration.IsHarvestable(profile, woodTool));

        var handTicks = BreakDuration.BreakTicks(Blocks.DiamondOre);
        var woodTicks = BreakDuration.BreakTicks(Blocks.DiamondOre, wood);
        Assert.True(woodTicks < handTicks);
    }

    [Fact]
    public void Iron_pickaxe_harvests_diamond_ore()
    {
        var iron = Tools.AsTool(ItemPalette.Current.Require("minecraft:iron_pickaxe"));
        Assert.True(Blocks.TryGetDigProfile(Blocks.DiamondOre, out var profile));
        Assert.True(BreakDuration.IsHarvestable(profile, iron));
    }

    [Fact]
    public void Stone_pickaxe_harvests_iron_ore_but_not_diamond_ore()
    {
        var stone = Tools.AsTool(ItemPalette.Current.Require("minecraft:stone_pickaxe"));
        Assert.True(Blocks.TryGetDigProfile(Blocks.IronOre, out var ironProfile));
        Assert.True(Blocks.TryGetDigProfile(Blocks.DiamondOre, out var diamondProfile));
        Assert.True(BreakDuration.IsHarvestable(ironProfile, stone));
        Assert.False(BreakDuration.IsHarvestable(diamondProfile, stone));
    }

    [Fact]
    public void Wood_pickaxe_harvests_coal_ore()
    {
        var wood = Tools.AsTool(ItemPalette.Current.Require("minecraft:wooden_pickaxe"));
        Assert.True(Blocks.TryGetDigProfile(Blocks.CoalOre, out var profile));
        Assert.True(BreakDuration.IsHarvestable(profile, wood));
    }

    [Fact]
    public void Unknown_block_without_DigProfile_returns_minus_one()
    {
        Assert.False(Blocks.TryGetDigProfile(int.MaxValue, out _));
        Assert.Equal(-1, BreakDuration.BreakTicks(int.MaxValue));
        Assert.Equal(-1, Blocks.BreakTicks(int.MaxValue));
    }
}

public class ToolWireTests
{
    public ToolWireTests()
    {
        Blocks.EnsureLoaded();
    }

    [Fact]
    public void CreativeCatalog_includes_twelve_tools()
    {
        var catalog = CreativeCatalog.CreateDefault(ItemPalette.Current);
        Assert.True(catalog.TryGet(CreativeCatalog.DiamondPickaxe, out var id, out var count));
        Assert.Equal(StackId.FromItem(ItemPalette.Current.Require("minecraft:diamond_pickaxe")), id);
        Assert.Equal(1, count);
        Assert.Equal(CreativeItemsLoader.FromEmbeddedResource(ItemPaletteLoader.FromEmbeddedResource()).Items.Count,
            catalog.SnapshotEntries().Count);
    }

    [Fact]
    public void CreativeContent_encodes_tool_with_zero_block_runtime()
    {
        var palette = ItemPaletteLoader.FromEmbeddedResource();
        var catalog = CreativeCatalog.CreateDefault(palette);
        var packet = CreativeContentBuilder.Build(catalog, palette);
        var diamond = packet.Items.Single(i => i.CreativeItemNetworkId == CreativeCatalog.DiamondPickaxe);
        Assert.Equal(palette.Require("minecraft:diamond_pickaxe"), diamond.Item.NetworkId);
        Assert.Equal(0, diamond.Item.BlockRuntimeId);
    }

    [Fact]
    public void A_dig_profile_is_the_blocks_hardness_plus_what_BDS_reported()
    {
        // Dirt: hardness 0.5 (block_properties.json); BDS tags it shovel-effective and drops it to a bare hand (vanilla_blocks.json).
        Assert.True(Blocks.TryGetDigProfile(Blocks.Dirt, out var dirt));
        Assert.Equal(new DigProfile(0.5, ToolKind.Shovel, Harvest.Any), dirt);

        // Stone: only a pickaxe gets its loot, any tier.
        Assert.True(Blocks.TryGetDigProfile(Blocks.Stone, out var stone));
        Assert.Equal(new DigProfile(1.5, ToolKind.Pickaxe, Harvest.Tools, ToolKind.Pickaxe, 0), stone);
    }
}

public class DigToolIntentTests

{
    public DigToolIntentTests()
    {
        Blocks.EnsureLoaded();
    }

    [Fact]
    public void Dig_start_with_iron_pick_snapshots_faster_need_on_stone()
    {
        var fx = new IntentTestFixture();
        var player = fx.AddInGamePlayer("miner");
        var pick = ItemPalette.Current.Require("minecraft:iron_pickaxe");
        Assert.True(player.Inventory.TrySetItem(0, pick, 1));
        player.SelectedHotbarSlot = 0;

        var handNeed = Blocks.BreakTicks(Blocks.Stone);
        var pickNeed = Blocks.BreakTicks(Blocks.Stone, StackId.FromItem(pick));
        Assert.True(pickNeed < handNeed);

        // The dig system times the break from the block that is really there (ADR §183).
        fx.World.SetBlock(2, Blocks.FlatSpawnY, 2, Blocks.Stone);
        Assert.True(player.Dig.SubmitDigStart(2, Blocks.FlatSpawnY, 2, startedTick: 10));
        new BlockDigSystem(fx.World).Tick(fx.Clock, fx.Players.Online);
        Assert.True(player.Dig.IsBreakTarget(2, Blocks.FlatSpawnY, 2));
        Assert.Equal(pickNeed, player.Dig.BreakRequiredTicks);
        Assert.Equal(StackId.FromItem(pick), player.Dig.DigHeldStackId);
    }

    [Fact]
    public void Mid_dig_tool_upgrade_preserves_progress_fraction()
    {
        var fx = new IntentTestFixture();
        var player = fx.AddInGamePlayer("swapper");
        var wood = ItemPalette.Current.Require("minecraft:wooden_pickaxe");
        var iron = ItemPalette.Current.Require("minecraft:iron_pickaxe");
        Assert.True(player.Inventory.TrySetItem(0, wood, 1));
        Assert.True(player.Inventory.TrySetItem(1, iron, 1));
        player.SelectedHotbarSlot = 0;

        var woodNeed = Blocks.BreakTicks(Blocks.Stone, StackId.FromItem(wood));
        var y = Blocks.FlatSpawnY;
        fx.World.SetBlock(3, y, 3, Blocks.Stone);
        Assert.Equal(Blocks.Stone, fx.World.GetBlock(3, y, 3));
        player.Dig.BeginBreak(3, y, 3, tick: fx.Clock.CurrentTick, requiredTicks: woodNeed, heldStackId: StackId.FromItem(wood));

        // Halfway through wood dig.
        fx.Clock.AdvanceBy(woodNeed / 2);
        player.SelectedHotbarSlot = 1;

        new BlockDigSystem(fx.World).Tick(fx.Clock, fx.Players.Online);

        var ironNeed = Blocks.BreakTicks(Blocks.Stone, StackId.FromItem(iron));
        Assert.Equal(StackId.FromItem(iron), player.Dig.DigHeldStackId);
        Assert.Equal(ironNeed, player.Dig.BreakRequiredTicks);
        // Started tick adjusted so ~50% progress remains.
        var elapsed = fx.Clock.CurrentTick - player.Dig.BreakStartedTick;
        Assert.InRange((int)elapsed, ironNeed / 2 - 1, ironNeed / 2 + 1);
    }

    [Fact]
    public void Dig_auth_skipped_when_BreakTicks_negative()
    {
        // Mirrors InGameAuthInputHandler: need < 0 → do not SubmitDigStart.
        var need = Blocks.BreakTicks(int.MaxValue - 3);
        Assert.Equal(-1, need);
        var fx = new IntentTestFixture();
        var player = fx.AddInGamePlayer("nodig");
        Assert.False(player.Dig.HasBreakTarget);
        Assert.False(player.Dig.TryGetDigAuth(1, 1, 1, out _, out _));
    }
}
