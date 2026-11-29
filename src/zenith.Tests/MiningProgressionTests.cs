using Zenith.Player;
using Zenith.World;
using Xunit;
using Zenith.Gameplay.WorldInteraction;

namespace Zenith.Tests;

/// <summary>
/// Phase XXVI — end-to-end mining/tool-tier progression: tool → break duration → harvest
/// eligibility → drop → inventory, through the same BlockEditSystem path a real dig uses.
/// </summary>
public class MiningProgressionTests
{
    public MiningProgressionTests()
    {
        Blocks.EnsureLoaded();
    }

    private static Zenith.Player.Player MineAt(IntentTestFixture fx, int x, int y, int z, int blockRuntimeId, int toolNetworkId)
    {
        var player = fx.AddInGamePlayer("miner");
        player.PositionX = x + 0.5f;
        player.PositionY = y;
        player.PositionZ = z + 0.5f;
        fx.World.SetBlock(x, y, z, blockRuntimeId);

        // Survival players seed a starter hotbar (slots 0-5) — clear it so slot 1 is a reliable,
        // predictable drop destination for these tests.
        player.Inventory.Clear();
        Assert.True(player.Inventory.TrySetItem(0, toolNetworkId, 1));
        player.SelectedHotbarSlot = 0;

        var need = Blocks.BreakTicks(blockRuntimeId, StackId.FromItem(toolNetworkId));
        Assert.True(need >= 0);
        player.Dig.BeginBreak(x, y, z, tick: fx.Clock.CurrentTick, requiredTicks: need, heldStackId: StackId.FromItem(toolNetworkId));
        if (need > 0)
            fx.Clock.AdvanceBy(need);
        Assert.True(player.Intents.SubmitBlockEdit(BlockEditIntent.BreakWithDig(x, y, z, player.Dig.BreakStartedTick, player.Dig.BreakRequiredTicks)));
        new BlockEditSystem(fx.Players, fx.World, fx.Context.Durability).Tick(fx.Clock, fx.Players.Online);

        Assert.Equal(Blocks.Air, fx.World.GetBlock(x, y, z));
        return player;
    }

    [Fact]
    public void Wood_pickaxe_breaks_diamond_ore_but_yields_no_drop()
    {
        var fx = new IntentTestFixture();
        var wood = ItemPalette.Current.Require("minecraft:wooden_pickaxe");
        var player = MineAt(fx, 5, 64, 5, Blocks.DiamondOre, wood);

        // Under MinHarvestTier — block breaks, nothing lands in inventory or on the floor.
        // Slot 0 legitimately holds the wooden pickaxe itself; every other slot must stay empty.
        Assert.False(player.Inventory.Get(0).IsEmpty);
        for (var i = 1; i < PlayerInventory.FullInventorySize; i++)
            Assert.True(player.Inventory.Get(i).IsEmpty);
        Assert.Empty(fx.World.FloorDrops.Snapshot());
    }

    private static void PickUpMinedLoot(IntentTestFixture fx, Zenith.Player.Player player, StackId expected)
    {
        Assert.True(player.Inventory.Get(1).IsEmpty);
        var drop = Assert.Single(fx.World.FloorDrops.Snapshot());
        Assert.Equal(expected, drop.Id);
        Assert.Equal(1, drop.Count);
        var pickup = new FloorDropSystem(fx.World);
        for (var tick = 0; tick < FloorDropStore.DefaultPickupDelay; tick++)
            pickup.Tick(fx.Clock, fx.Players.Online);
        Assert.Empty(fx.World.FloorDrops.Snapshot());
    }

    [Fact]
    public void Iron_pickaxe_breaks_diamond_ore_and_the_diamond_item_lands_in_inventory()
    {
        var fx = new IntentTestFixture();
        var iron = ItemPalette.Current.Require("minecraft:iron_pickaxe");
        var player = MineAt(fx, 6, 64, 6, Blocks.DiamondOre, iron);

        var diamond = fx.Context.ItemPalette.Require("minecraft:diamond");
        PickUpMinedLoot(fx, player, StackId.FromItem(diamond));
        var slot = player.Inventory.Get(1); // slot 0 holds the pickaxe
        Assert.Equal(StackId.FromItem(diamond), slot.Id);
        Assert.Equal(1, slot.Count);
    }

    [Fact]
    public void Stone_pickaxe_harvests_iron_ore_which_drops_raw_iron()
    {
        var fx = new IntentTestFixture();
        var stone = ItemPalette.Current.Require("minecraft:stone_pickaxe");
        var player = MineAt(fx, 7, 64, 7, Blocks.IronOre, stone);

        var rawIron = StackId.FromItem(fx.Context.ItemPalette.Require("minecraft:raw_iron"));
        PickUpMinedLoot(fx, player, rawIron);
        var slot = player.Inventory.Get(1);
        Assert.Equal(rawIron, slot.Id);
        Assert.Equal(1, slot.Count);
    }

    [Fact]
    public void Wood_pickaxe_harvests_coal_ore_and_gets_the_coal_item()
    {
        var fx = new IntentTestFixture();
        var wood = ItemPalette.Current.Require("minecraft:wooden_pickaxe");
        var player = MineAt(fx, 8, 64, 8, Blocks.CoalOre, wood);

        var coal = fx.Context.ItemPalette.Require("minecraft:coal");
        PickUpMinedLoot(fx, player, StackId.FromItem(coal));
        var slot = player.Inventory.Get(1);
        Assert.Equal(StackId.FromItem(coal), slot.Id);
        Assert.Equal(1, slot.Count);
    }

    /// <summary>
    /// Diagnosis S4 / ADR §186: a netherite or golden pickaxe used to be unknown, so stone dug at bare-hand speed and dropped nothing. Every
    /// pickaxe tier now harvests stone into cobblestone, each faster than the hand, and the faster tiers dig in fewer ticks.
    /// </summary>
    [Theory]
    [InlineData("wooden")]
    [InlineData("stone")]
    [InlineData("copper")]
    [InlineData("iron")]
    [InlineData("golden")]
    [InlineData("diamond")]
    [InlineData("netherite")]
    public void Every_pickaxe_tier_mines_stone_into_cobblestone(string tier)
    {
        var fx = new IntentTestFixture();
        var pickaxe = ItemPalette.Current.Require($"minecraft:{tier}_pickaxe");
        Assert.True(Blocks.BreakTicks(Blocks.Stone, StackId.FromItem(pickaxe)) < Blocks.BreakTicks(Blocks.Stone));

        var player = MineAt(fx, 9, 64, 9, Blocks.Stone, pickaxe);

        PickUpMinedLoot(fx, player, StackId.FromBlock(Blocks.Cobblestone));
        Assert.Equal(StackId.FromBlock(Blocks.Cobblestone), player.Inventory.Get(1).Id);
    }

    [Fact]
    public void Better_pickaxes_dig_stone_in_fewer_ticks()
    {
        // Mining efficiency by tier: wood 2, stone 4, copper 5, iron 6, diamond 8, netherite 9, gold 12.
        string[] bySpeed = ["wooden", "stone", "copper", "iron", "diamond", "netherite", "golden"];
        var ticks = bySpeed.Select(t => Blocks.BreakTicks(Blocks.Stone, StackId.FromItem(ItemPalette.Current.Require($"minecraft:{t}_pickaxe")))).ToArray();
        for (var i = 1; i < ticks.Length; i++)
            Assert.True(ticks[i] <= ticks[i - 1], $"{bySpeed[i]} ({ticks[i]}) is not faster than {bySpeed[i - 1]} ({ticks[i - 1]})");
        Assert.True(ticks[^1] < ticks[0]);
    }
}
