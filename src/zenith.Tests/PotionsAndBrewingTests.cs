using Xunit;
using Zenith.Ecs;
using Zenith.Gameplay.Entities;
using Zenith.Gameplay.Inventory;
using Zenith.Gameplay.Permissions;
using Zenith.Gameplay.Policy;
using Zenith.Gameplay.Survival;
using Zenith.Gameplay.WorldInteraction;
using Zenith.Modules.Protect;
using Zenith.Player;
using Zenith.World;

namespace Zenith.Tests;

public sealed class PotionsAndBrewingTests
{
    [Fact]
    public void Potion_table_and_brewing_registry_load_and_validate_embedded_data()
    {
        var palette = ItemPaletteLoader.FromEmbeddedResource();
        var potions = PotionTable.Default;

        Assert.True(potions.Definitions.Count >= 43);
        Assert.True(potions.TryFind("water", out var water));
        Assert.Equal(PotionTable.WaterId, water.Id);
        Assert.Empty(water.Effects);

        Assert.True(potions.TryFind("slow_falling", out var slowFalling));
        var sfEffect = Assert.Single(slowFalling.Effects);
        Assert.Equal(EffectType.SlowFalling, sfEffect.Type);
        Assert.Equal(1800, sfEffect.DurationTicks);

        var brewing = BrewingRecipeRegistry.CreateDefault(palette);
        Assert.NotEmpty(brewing.Mixes);
        Assert.Equal(2, brewing.Containers.Count);
        Assert.True(brewing.IsFuel(StackId.FromItem(palette.Require(ItemNames.BlazePowder))));
        Assert.True(brewing.IsReagent(StackId.FromItem(palette.Require(ItemNames.NetherWart))));
        Assert.True(brewing.IsBottle(StackId.FromItem(palette.Require(ItemNames.Potion))));
        Assert.True(brewing.IsBottle(StackId.FromItem(palette.Require(ItemNames.SplashPotion))));
        Assert.True(brewing.IsBottle(StackId.FromItem(palette.Require(ItemNames.LingeringPotion))));
    }

    [Fact]
    public void Golden_apple_pufferfish_and_drinkable_potion_apply_effects_and_leave_glass_bottle()
    {
        var fx = new IntentTestFixture();
        var player = fx.AddInGamePlayer("eater");
        player.Hunger = 12f;
        var hunger = new HungerSystem(fx.Context.ItemPalette, fx.Players, new Random(1));
        var palette = fx.Context.ItemPalette;

        // 1. Golden apple -> Regeneration II (100t) + Absorption I (2400t, +4 shield).
        var goldenApple = StackId.FromItem(palette.Require("minecraft:golden_apple"));
        player.Inventory.TrySet(0, goldenApple, 1);
        player.SelectedHotbarSlot = 0;
        Assert.True(player.Intents.SubmitEatIntent(0, player.Inventory.Get(0)));
        hunger.Tick(fx.Clock, fx.Players.Online);
        for (var i = 0; i < 32; i++)
        {
            fx.Clock.Advance();
            hunger.Tick(fx.Clock, fx.Players.Online);
        }

        Assert.True(player.Inventory.Get(0).IsEmpty);
        Assert.Equal(2, player.Effects.LevelOf(EffectType.Regeneration));
        Assert.Equal(1, player.Effects.LevelOf(EffectType.Absorption));
        Assert.Equal(4f, player.Body.Health.Absorption);

        // 2. Pufferfish -> Poison II + Hunger III + Nausea I.
        var pufferfish = StackId.FromItem(palette.Require("minecraft:pufferfish"));
        player.Hunger = 14f;
        player.Inventory.TrySet(0, pufferfish, 1);
        Assert.True(player.Intents.SubmitEatIntent(0, player.Inventory.Get(0)));
        hunger.Tick(fx.Clock, fx.Players.Online);
        for (var i = 0; i < 32; i++)
        {
            fx.Clock.Advance();
            hunger.Tick(fx.Clock, fx.Players.Online);
        }

        Assert.Equal(2, player.Effects.LevelOf(EffectType.Poison));
        Assert.Equal(3, player.Effects.LevelOf(EffectType.Hunger));
        Assert.Equal(1, player.Effects.LevelOf(EffectType.Nausea));

        // 3. Drinkable swiftness potion -> Speed I (3600t) even at full hunger, leaving a glass_bottle.
        player.Hunger = 20f;
        Assert.True(PotionTable.Default.TryFind("swiftness", out var swiftness));
        var swiftnessBottle = StackId.FromItem(palette.Require(ItemNames.Potion), swiftness.Id);
        player.Inventory.TrySet(0, swiftnessBottle, 1);
        Assert.True(player.Intents.SubmitEatIntent(0, player.Inventory.Get(0)));
        hunger.Tick(fx.Clock, fx.Players.Online);
        for (var i = 0; i < 32; i++)
        {
            fx.Clock.Advance();
            hunger.Tick(fx.Clock, fx.Players.Online);
        }

        Assert.Equal(1, player.Effects.LevelOf(EffectType.Speed));
        var remainder = player.Inventory.Get(0);
        Assert.Equal(1, remainder.Count);
        Assert.Equal(StackId.FromItem(palette.Require(ItemNames.GlassBottle)), remainder.Id);
    }

    [Fact]
    public void Slow_falling_suppresses_fall_damage_on_hard_landing()
    {
        var fx = new IntentTestFixture();
        var player = fx.AddInGamePlayer("glider");
        fx.World.SetBlock(0, 63, 0, Blocks.Stone);
        player.PositionX = 0.5f;
        player.PositionY = 75f;
        player.PositionZ = 0.5f;
        player.FallPeakY = 75f;
        player.IsOnGround = false;

        EffectSystem.Give(player, fx.Players, EffectType.SlowFalling, 0, 600, fx.Clock.CurrentTick, fx.Players.Online);
        var movement = new MovementSystem(fx.Players);

        player.Intents.SubmitMovementInput(new MovementInputState
        {
            InputTick = 1,
            X = 0.5f,
            Y = 64f,
            Z = 0.5f,
            OnGround = true
        });

        fx.Clock.Advance();
        movement.Tick(fx.Clock, fx.Players.Online);

        Assert.Equal(20f, player.Health);
        Assert.False(player.IsDead);
    }

    [Fact]
    public void Glass_bottle_fills_water_potion_from_water_source()
    {
        var fx = new IntentTestFixture();
        var player = fx.AddInGamePlayer("alchemist");
        player.PositionX = 0.5f;
        player.PositionY = 65f;
        player.PositionZ = 0.5f;
        fx.World.SetBlock(1, 64, 0, Blocks.Water);

        var palette = fx.Context.ItemPalette;
        var glassBottle = StackId.FromItem(palette.Require(ItemNames.GlassBottle));
        player.Inventory.Clear();
        player.Inventory.TrySet(0, glassBottle, 3);
        player.SelectedHotbarSlot = 0;

        var stores = new EntityRuntime();
        var damage = new DamageDispatch();
        var mobEffects = new LivingBodies(fx.Players, stores, damage);
        var itemUse = new ItemUseSystem(
            fx.World, fx.Players, palette, fx.Context.EnvironmentPolicies, stores,
            new ProjectileSystem(fx.World, fx.Players, stores, damage, new PlayerSpatialIndex()),
            new TransientActorSystem(fx.Players, stores, mobEffects), mobEffects);
        Assert.True(player.Intents.SubmitItemUse(ItemUseIntent.OnBlock(0, glassBottle, 1, 64, 0, face: 1)));

        fx.Clock.Advance();
        itemUse.Tick(fx.Clock, fx.Players.Online);

        Assert.Equal(2, player.Inventory.Get(0).Count);
        Assert.Equal(glassBottle, player.Inventory.Get(0).Id);

        var expectedWaterBottle = StackId.FromItem(palette.Require(ItemNames.Potion), PotionTable.WaterId);
        Assert.Equal(expectedWaterBottle, player.Inventory.Get(1).Id);
        Assert.Equal(1, player.Inventory.Get(1).Count);
        Assert.Equal(Blocks.Water, fx.World.GetBlock(1, 64, 0));
    }

    [Fact]
    public void Thrown_splash_water_douses_fire_and_splash_lingering_and_tipped_arrow_apply_effects()
    {
        var fx = new IntentTestFixture();
        var thrower = fx.AddInGamePlayer("thrower");
        thrower.PositionX = 0.5f;
        thrower.PositionY = 65f;
        thrower.PositionZ = 0.5f;
        thrower.Pitch = 90f; // aim straight down
        thrower.Yaw = 0f;

        var bystander = fx.AddInGamePlayer("bystander");
        bystander.PositionX = 1.5f;
        bystander.PositionY = 65f;
        bystander.PositionZ = 0.5f;

        for (var x = -2; x <= 4; x++)
        for (var z = -2; z <= 2; z++)
            fx.World.SetBlock(x, 64, z, Blocks.Stone);
        // The bottle leaves 20 degrees above the look (the pack's angle_offset, ADR §221), so thrown straight down it lands a block
        // ahead of the thrower: the fire is there.
        fx.World.SetBlock(0, 65, 1, Blocks.Fire);

        var palette = fx.Context.ItemPalette;
        var stores = new EntityRuntime();
        var damage = new DamageDispatch();
        var spatial = new PlayerSpatialIndex();
        spatial.Rebuild(fx.Players.Online);
        var mobEffects = new LivingBodies(fx.Players, stores, damage);
        var projectiles = new ProjectileSystem(fx.World, fx.Players, stores, damage, spatial, new Random(1));
        var transients = new TransientActorSystem(fx.Players, stores, mobEffects);
        var itemUse = new ItemUseSystem(
            fx.World, fx.Players, palette, fx.Context.EnvironmentPolicies, stores,
            projectiles, transients, mobEffects);

        // 1. Splash water bottle -> douses nearby fire block on impact.
        var splashWater = StackId.FromItem(palette.Require(ItemNames.SplashPotion), PotionTable.WaterId);
        thrower.Inventory.TrySet(0, splashWater, 1);
        thrower.SelectedHotbarSlot = 0;
        Assert.True(thrower.Intents.SubmitItemUse(ItemUseIntent.Air(0, splashWater)));
        itemUse.Tick(fx.Clock, fx.Players.Online);
        Assert.True(thrower.Inventory.Get(0).IsEmpty);

        for (var t = 0; t < 15 && projectiles.Projectiles.Count > 0; t++)
        {
            fx.Clock.Advance();
            spatial.Rebuild(fx.Players.Online);
            projectiles.Tick(fx.Clock, fx.Players.Online);
        }
        Assert.Equal(World.World.AirRuntimeId, fx.World.GetBlock(0, 65, 1));

        // 2. Splash swiftness -> grants Speed to nearby bystander.
        Assert.True(PotionTable.Default.TryFind("swiftness", out var swiftness));
        var splashSwiftness = StackId.FromItem(palette.Require(ItemNames.SplashPotion), swiftness.Id);
        thrower.Inventory.TrySet(0, splashSwiftness, 1);
        Assert.True(thrower.Intents.SubmitItemUse(ItemUseIntent.Air(0, splashSwiftness)));
        itemUse.Tick(fx.Clock, fx.Players.Online);

        for (var t = 0; t < 15 && projectiles.Projectiles.Count > 0; t++)
        {
            fx.Clock.Advance();
            spatial.Rebuild(fx.Players.Online);
            projectiles.Tick(fx.Clock, fx.Players.Online);
        }
        Assert.Equal(1, bystander.Effects.LevelOf(EffectType.Speed));
        bystander.Body.Clear();

        // 3. Lingering regeneration -> spawns AreaEffectCloud that pulses 1/4-duration effect after grace window.
        Assert.True(PotionTable.Default.TryFind("regeneration", out var regen));
        var lingeringRegen = StackId.FromItem(palette.Require(ItemNames.LingeringPotion), regen.Id);
        thrower.Inventory.TrySet(0, lingeringRegen, 1);
        Assert.True(thrower.Intents.SubmitItemUse(ItemUseIntent.Air(0, lingeringRegen)));
        itemUse.Tick(fx.Clock, fx.Players.Online);

        for (var t = 0; t < 15 && projectiles.Projectiles.Count > 0; t++)
        {
            fx.Clock.Advance();
            spatial.Rebuild(fx.Players.Online);
            projectiles.Tick(fx.Clock, fx.Players.Online);
        }

        for (var t = 0; t < 20 && bystander.Effects.LevelOf(EffectType.Regeneration) == 0; t++)
        {
            fx.Clock.Advance();
            transients.Tick(fx.Clock, fx.Players.Online);
        }
        Assert.Equal(1, bystander.Effects.LevelOf(EffectType.Regeneration));
        var activeRegen = bystander.Effects.Active[EffectType.Regeneration];
        var remaining = (int)(activeRegen.ExpiresAtTick - fx.Clock.CurrentTick);
        Assert.InRange(remaining, 200, regen.Effects[0].DurationTicks / 4);

        // 4. Tipped arrow of poison -> player shot hits ECS mob (1/8-duration Poison + arrow damage),
        //    and ranged-actor shot hits player (1/8-duration Poison + arrow damage).
        var creepers = new CreeperSystem(fx.World, fx.Players, stores, palette, fx.Context.EnvironmentPolicies, new Random(1));
        damage.Register(creepers);
        var creeperId = creepers.SpawnCreeper(2.1f, 65f, 0.5f);

        Assert.True(PotionTable.Default.TryFind("poison", out var poison));
        thrower.Pitch = 0f;
        thrower.Yaw = -90f; // Bedrock yaw -90 faces +X (towards creeper at X = 2.1)

        // An arrow is not thrown by hand (ADR §207): the player's shot is launched as a bow would launch it. A player's arrow hits the
        // players in its way (ADR §401), so the bystander steps out of the line of fire first.
        bystander.PositionZ = 5f;
        spatial.Rebuild(fx.Players.Online);
        var tippedImpact = new PotionImpact(fx.World, fx.Context.EnvironmentPolicies, fx.Players, mobEffects, transients);
        Assert.True(projectiles.LaunchFromPlayer(ProjectileConfig.TippedArrow(poison, tippedImpact.OnTippedArrow), thrower, fx.Players.Online));

        for (var t = 0; t < 15 && projectiles.Projectiles.Count > 0; t++)
        {
            fx.Clock.Advance();
            spatial.Rebuild(fx.Players.Online);
            projectiles.Tick(fx.Clock, fx.Players.Online);
        }
        Assert.True(stores.Bodies.TryGet(creeperId, out var creeperBody));
        Assert.Equal(1, creeperBody.Body.Effects.LevelOf(EffectType.Poison));
        Assert.True(creeperBody.Body.Health.Current < 20f);

        bystander.PositionX = 2.1f;
        bystander.PositionY = 65f;
        bystander.PositionZ = 3.5f;
        bystander.Body.Clear();
        var actorOwnerId = fx.Players.AllocateRuntimeId();
        Assert.True(projectiles.TrySpawn(
            ProjectileConfig.TippedArrow(poison, new PotionImpact(fx.World, fx.Context.EnvironmentPolicies, fx.Players, mobEffects, new TransientActorSystem(fx.Players, stores, mobEffects)).OnTippedArrow),
            actorOwnerId, 0.5f, 66.2f, 3.5f, 1.6f, 0f, 0f, fx.Players.Online));
        for (var t = 0; t < 15 && projectiles.Projectiles.Count > 0; t++)
        {
            fx.Clock.Advance();
            spatial.Rebuild(fx.Players.Online);
            projectiles.Tick(fx.Clock, fx.Players.Online);
        }
        Assert.Equal(1, bystander.Effects.LevelOf(EffectType.Poison));
        Assert.True(bystander.Health < 20f);
    }

    [Fact]
    public void Crafting_tipped_arrows_works_with_aux_and_potion_nbt_tag()
    {
        var fx = new IntentTestFixture();
        var player = fx.AddInGamePlayer("letcher");
        var palette = fx.Context.ItemPalette;
        var recipes = fx.Context.Recipes;

        Assert.True(PotionTable.Default.TryFind("swiftness", out var swiftness));
        var netId = recipes.NetIdOf("minecraft:tipped_arrow_swiftness");
        var arrow = new InventorySlot(StackId.FromItem(palette.Require(ItemNames.Arrow)), 1);

        // 1. Standard Bedrock Aux-encoded lingering potion in center of 3x3 grid.
        var lingeringAux = new InventorySlot(StackId.FromItem(palette.Require(ItemNames.LingeringPotion), swiftness.Id), 1);
        for (var i = 0; i < 9; i++)
            player.Windows.TableCraftUi.TrySetGrid(i, i == 4 ? lingeringAux : arrow);

        Assert.True(recipes.TryCraftFromGrid(player.Windows.TableCraftUi, netId, out var craftedAux, times: 1, isAtCraftingTable: true));
        Assert.Equal(8, craftedAux.Count);
        Assert.Equal(swiftness.Id + 1, craftedAux.Id.Aux);
        Assert.True(PotionItems.TryResolveTippedArrow(palette, craftedAux.Id, out var resolved));
        Assert.Equal("swiftness", resolved.Name);

        // 2. Aux == 0 stack carrying explicit "Potion" NBT string tag also matches and resolves!
        var taggedLingeringId = PotionItems.WithPotionTag(StackId.FromItem(palette.Require(ItemNames.LingeringPotion)), "minecraft:swiftness");
        for (var i = 0; i < 9; i++)
            player.Windows.TableCraftUi.TrySetGrid(i, i == 4 ? new InventorySlot(taggedLingeringId, 1) : arrow);

        Assert.True(recipes.TryCraftFromGrid(player.Windows.TableCraftUi, netId, out var craftedTagged, times: 1, isAtCraftingTable: true));
        Assert.Equal(8, craftedTagged.Count);
        Assert.Equal(swiftness.Id + 1, craftedTagged.Id.Aux);

        var taggedArrowId = PotionItems.WithPotionTag(StackId.FromItem(palette.Require(ItemNames.Arrow)), "swiftness");
        Assert.True(PotionItems.TryResolveTippedArrow(palette, taggedArrowId, out var resolvedTaggedArrow));
        Assert.Equal("swiftness", resolvedTaggedArrow.Name);
    }

    [Fact]
    public void Brewing_stand_brews_chain_syncs_bottles_persists_column_respects_protect_and_spills_on_break()
    {
        var fx = new IntentTestFixture();
        var palette = fx.Context.ItemPalette;

        // ProtectModule veto check on another stand at (10, 65, 10).
        Assert.True(fx.Context.Protect.Regions.TryAdd(ProtectRegion.Between("lab", 9, 60, 9, 11, 70, 11), out _));

        for (var x = 0; x <= 12; x++)
        for (var z = 0; z <= 12; z++)
            fx.World.SetBlock(x, 64, z, Blocks.Stone);

        fx.World.SetBlock(10, 65, 10, Blocks.BrewingStand);
        fx.World.BrewingStands.Ensure(10, 65, 10);

        var visitor = fx.AddInGamePlayer("visitor");
        visitor.PositionX = 10.5f;
        visitor.PositionY = 65f;
        visitor.PositionZ = 9.5f;
        var inventorySystem = fx.CreateInventorySystem();

        Assert.True(visitor.Windows.SubmitWindowIntent(InventoryWindowIntent.OpenBrewingStand(10, 65, 10)));
        inventorySystem.Tick(fx.Clock, fx.Players.Online);
        Assert.Null(visitor.Windows.OpenBrewingStand);

        // Place a brewing stand at (2, 65, 2) via BlockEditSystem outside protected region.
        var brewer = fx.AddInGamePlayer("brewer");
        brewer.PositionX = 2.5f;
        brewer.PositionY = 65f;
        brewer.PositionZ = 1.5f;
        var standItem = StackId.FromItem(palette.Require(ItemNames.BrewingStand));
        brewer.Inventory.TrySet(0, standItem, 1);
        brewer.SelectedHotbarSlot = 0;

        var blockEdits = new BlockEditSystem(fx.Players, fx.World, fx.Context.Durability, fx.Context.BlockPolicies, fx.Context.EventBus);
        Assert.True(brewer.Intents.SubmitBlockEdit(BlockEditIntent.Set(2, 65, 2, Blocks.BrewingStand, 0, standItem)));
        blockEdits.Tick(fx.Clock, fx.Players.Online);

        Assert.True(Blocks.IsBrewingStand(fx.World.GetBlock(2, 65, 2)));
        Assert.True(fx.World.BrewingStands.TryGet(2, 65, 2, out var stand));

        // Open container window and verify session registration.
        Assert.True(brewer.Windows.SubmitWindowIntent(InventoryWindowIntent.OpenBrewingStand(2, 65, 2)));
        inventorySystem.Tick(fx.Clock, fx.Players.Online);
        Assert.Equal((2, 65, 2), brewer.Windows.OpenBrewingStand);
        Assert.Contains(brewer.RuntimeId, stand.Openers);

        // Transfer blaze powder fuel (slot 4), water bottle (slot 1), nether wart (slot 0) via InventorySlots, and sync bottle state bits.
        var slots = new InventorySlots(fx.World, new ContainerAccessGuard(fx.Context.ContainerPolicies));
        var blazePowder = StackId.FromItem(palette.Require(ItemNames.BlazePowder));
        var waterBottle = StackId.FromItem(palette.Require(ItemNames.Potion), PotionTable.WaterId);
        var netherWart = StackId.FromItem(palette.Require(ItemNames.NetherWart));
        var sugar = StackId.FromItem(palette.Require("minecraft:sugar"));
        var glassBottle = StackId.FromItem(palette.Require(ItemNames.GlassBottle));

        brewer.Inventory.TrySet(1, blazePowder, 1);
        brewer.Inventory.TrySet(2, waterBottle, 1);
        brewer.Inventory.TrySet(3, netherWart, 1);
        brewer.Inventory.TrySet(4, sugar, 1);
        brewer.Inventory.TrySet(5, glassBottle, 3);

        // Reject invalid item in fuel slot (sugar) and multi-item transfer into bottle slot (>1 glass bottle).
        Assert.False(slots.TryTransfer(brewer, InventorySlotReference.Player(4), InventorySlotReference.OpenContainer(BrewingStandEntity.FuelSlot), 1));
        Assert.False(slots.TryTransfer(brewer, InventorySlotReference.Player(5), InventorySlotReference.OpenContainer(2), 2));

        Assert.True(slots.TryTransfer(brewer, InventorySlotReference.Player(1), InventorySlotReference.OpenContainer(BrewingStandEntity.FuelSlot), 1));
        Assert.True(slots.TryTransfer(brewer, InventorySlotReference.Player(2), InventorySlotReference.OpenContainer(BrewingStandEntity.FirstBottleSlot), 1));
        Assert.True(slots.TryTransfer(brewer, InventorySlotReference.Player(3), InventorySlotReference.OpenContainer(BrewingStandEntity.ReagentSlot), 1));

        BrewingStandBottleSync.Sync(fx.World, 2, 65, 2, stand, fx.Players.Online);
        Assert.Equal(Blocks.BrewingStandWithBottles(true, false, false), fx.World.GetBlock(2, 65, 2));

        // Brew 1: water + nether_wart -> awkward (tick 1 consumes blaze powder -> 20 charges & starts 400t timer; +400 ticks completes).
        var brewingSystem = new BrewingStandSystem(fx.World, fx.Context.Brewing);
        for (var i = 0; i <= BrewingStandEntity.MaxBrewTime; i++)
        {
            fx.Clock.Advance();
            brewingSystem.Tick(fx.Clock, fx.Players.Online);
        }

        Assert.True(PotionTable.Default.TryFind("awkward", out var awkward));
        Assert.Equal(awkward.Id, stand.Slots[BrewingStandEntity.FirstBottleSlot].Id.Aux);
        Assert.Equal(19, stand.FuelAmount);
        Assert.True(stand.Slots[BrewingStandEntity.ReagentSlot].IsEmpty);

        // Brew 2: awkward + sugar -> swiftness.
        stand.Slots[BrewingStandEntity.ReagentSlot] = new InventorySlot(sugar, 1);
        for (var i = 0; i <= BrewingStandEntity.MaxBrewTime; i++)
        {
            fx.Clock.Advance();
            brewingSystem.Tick(fx.Clock, fx.Players.Online);
        }
        Assert.True(PotionTable.Default.TryFind("swiftness", out var swiftness));
        Assert.Equal(swiftness.Id, stand.Slots[BrewingStandEntity.FirstBottleSlot].Id.Aux);
        Assert.Equal(18, stand.FuelAmount);

        // Column persistence round-trip mid-brew!
        var gunpowder = StackId.FromItem(palette.Require(ItemNames.Gunpowder));
        stand.Slots[BrewingStandEntity.ReagentSlot] = new InventorySlot(gunpowder, 1);
        fx.Clock.Advance();
        brewingSystem.Tick(fx.Clock, fx.Players.Online); // BrewTime = 400
        fx.Clock.Advance();
        brewingSystem.Tick(fx.Clock, fx.Players.Online); // BrewTime = 399
        Assert.Equal(399, stand.BrewTime);

        WorldColumn? capturedColumn = null;
        fx.World.ForEachLoadedColumn(col =>
        {
            if (col.Coord == new ChunkCoord(0, 0))
                capturedColumn = col;
        });
        Assert.NotNull(capturedColumn);
        var encoded = ColumnCodec.Encode(capturedColumn, fx.Context.BlockPalette);
        var decoded = ColumnCodec.Decode(encoded, new ChunkCoord(0, 0), 0, fx.Context.BlockPalette);
        Assert.True(decoded.TryGetEntity(2, 65, 2, out var rawEntity));
        var rehydrated = Assert.IsType<BrewingStandEntity>(rawEntity);
        Assert.Equal(399, rehydrated.BrewTime);
        Assert.Equal(18, rehydrated.FuelAmount);
        Assert.Equal(20, rehydrated.FuelTotal);
        Assert.Equal(swiftness.Id, rehydrated.Slots[BrewingStandEntity.FirstBottleSlot].Id.Aux);
        Assert.Equal(gunpowder, rehydrated.Slots[BrewingStandEntity.ReagentSlot].Id);

        // Finish Brew 3: swiftness + gunpowder -> splash_potion of swiftness.
        while (stand.BrewTime > 0)
        {
            fx.Clock.Advance();
            brewingSystem.Tick(fx.Clock, fx.Players.Online);
        }
        Assert.Equal(palette.Require(ItemNames.SplashPotion), stand.Slots[BrewingStandEntity.FirstBottleSlot].Id.Value);
        Assert.Equal(swiftness.Id, stand.Slots[BrewingStandEntity.FirstBottleSlot].Id.Aux);

        // Break the brewing stand with a wooden pickaxe: closes open window, removes entity, and drops bottle + stand item.
        var pickaxe = StackId.FromItem(palette.Require("minecraft:wooden_pickaxe"));
        brewer.Inventory.TrySet(0, pickaxe, 1);
        brewer.SelectedHotbarSlot = 0;

        var digStart = fx.Clock.CurrentTick;
        for (var i = 0; i < 60; i++)
            fx.Clock.Advance();
        Assert.True(brewer.Intents.SubmitBlockEdit(BlockEditIntent.BreakWithDig(2, 65, 2, digStart, digRequiredTicks: 20)));
        blockEdits.Tick(fx.Clock, fx.Players.Online);

        Assert.Equal(World.World.AirRuntimeId, fx.World.GetBlock(2, 65, 2));
        Assert.Null(brewer.Windows.OpenBrewingStand);
        Assert.False(fx.World.BrewingStands.TryGet(2, 65, 2, out _));

        var floorDrops = fx.World.FloorDrops.SnapshotViews();
        Assert.Contains(floorDrops, d => d.Id.Value == palette.Require(ItemNames.SplashPotion) && d.Id.Aux == swiftness.Id);
        Assert.Contains(floorDrops, d => d.Id == standItem);
    }
}
