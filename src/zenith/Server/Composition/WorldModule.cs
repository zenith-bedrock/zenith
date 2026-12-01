using Zenith.Gameplay.Inventory;
using Zenith.Gameplay.Replication;
using Zenith.Gameplay.Survival;
using Zenith.Gameplay.WorldInteraction;
using Zenith.Gameplay.WorldInteraction.Fluids;
using Zenith.Gameplay.WorldInteraction.RandomTicks;
using Zenith.Session;

namespace Zenith.Server.Composition;

/// <summary>Blocks, inventory, survival and chunk streaming: the systems that change the world and publish it.</summary>
/// <param name="entities">What the entity module built that items thrown or drunk here act on (ADR §182).</param>
sealed class WorldModule(EntityModuleOutputs entities)
{
    public const string Name = "world";

    /// <summary>The one system shutdown must reach: it settles in-flight sand and gravel into the world before the final flush (ADR §57).</summary>
    public GravitySystem Gravity { get; private set; } = null!;

    public void Register(ServerServices s)
    {
        Gravity = new GravitySystem(s.World, s.Players, s.EnvironmentPolicies);

        s.Register(new WorldStateSyncSystem(s.World));
        s.Register(new WeatherSystem(s.World));
        s.Register(new BlockDigSystem(s.World));
        s.Register(new BlockEditSystem(s.Players, s.World, s.Durability, s.BlockPolicies, s.Events));
        // Right after edits: a bucket is a block edit with its own item rules; the water it pours flows in block-update below.
        s.Register(new BucketSystem(s.World, s.Players, s.Buckets, s.BlockPolicies, s.Events, s.Durability, s.Spawner));
        s.Register(new ItemUseSystem(
            s.World, s.Players, s.ItemPalette, s.EnvironmentPolicies, s.Entities,
            entities.Projectiles, entities.Transients, entities.Bodies, s.Spawner));
        // After the held-action step that submits a bow's draw and release (ADR §401).
        s.Register(new RangedWeaponSystem(
            s.World, s.Players, s.ItemPalette, s.EnvironmentPolicies, entities.Projectiles, entities.Transients, entities.Bodies));
        s.Register(Gravity);
        // After edits and gravity: reacts to everything they wrote this tick (a plant whose soil was just dug, a door without ground).
        var blockUpdates = new BlockUpdateSystem(s.World, s.Players, s.EnvironmentPolicies);
        s.Register(blockUpdates);
        // Right after the block updates: it learns its components from the cells they fanned out (ADR §407).
        s.Register(new Gameplay.WorldInteraction.Redstone.RedstoneSystem(s.World, blockUpdates, s.EnvironmentPolicies));
        s.Register(new RandomTickSystem(s.World, RandomTickBehaviors.Default(), s.EnvironmentPolicies));
        s.Register(new FloorDropSystem(s.World));
        s.Register(new ExperienceOrbSystem(s.World));
        s.Register(new InventorySystem(s.Players, s.World, s.Recipes, s.Creative, s.ContainerPolicies));
        s.Register(new BrewingStandSystem(s.World, s.Brewing));
        s.Register(new FurnaceSystem(s.World, s.FurnaceRecipes, s.FurnaceFuels, s.EnvironmentPolicies));
        s.Register(new CampfireSystem(s.World, s.Players, s.FurnaceRecipes));
        // After Inventory: eating also mutates the held stack and must land before Equipment diffs it.
        s.Register(new HungerSystem(s.ItemPalette, s.Players));
        // After movement and hunger: judges where the player ended up this tick (breath, lava).
        s.Register(new EffectSystem(entities.Bodies, s.Gate)); // players and mobs alike (ADR §191)
        // Inventory/blocks may change the selected held stack; replicate the final same-tick state.
        s.Register(new EquipmentSystem());
        s.Register(new JoinSystem());
        s.Register(new ChunkStreamSystem(s.World, s.Diagnostics.Worldgen));
        s.Register(new ChunkResidencySystem(s.World, s.ChunkResidencySweepIntervalTicks));
        // Last: a departure is announced only after everything this tick that finishes a departed player's work has run.
        s.Register(new PresenceSystem(s.Players, s.Events));
    }
}
