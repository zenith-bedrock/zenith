using Zenith.Gameplay.Inventory;
using Zenith.Gameplay.Replication;
using Zenith.Gameplay.Survival;
using Zenith.Gameplay.WorldInteraction;
using Zenith.Gameplay.WorldInteraction.Fluids;
using Zenith.Gameplay.WorldInteraction.RandomTicks;
using Zenith.Session;

namespace Zenith.Server.Composition;

/// <summary>
/// Blocks, inventory, survival and chunk streaming: the systems that change the world and publish it. A system bound to a world is
/// registered once per dimension, ticked with the players standing in it (ADR §301); the rest run once for every player.
/// </summary>
/// <param name="entities">What the entity module built that items thrown or drunk here act on (ADR §182).</param>
sealed class WorldModule(EntityModuleOutputs entities)
{
    public const string Name = "world";

    private readonly List<GravitySystem> _gravities = [];

    /// <summary>The systems shutdown must reach, one per dimension: they settle in-flight sand and gravel before the final flush (ADR §57).</summary>
    public IReadOnlyList<GravitySystem> Gravities => _gravities;

    public void Register(ServerServices s)
    {
        s.Register(new WorldStateSyncSystem(s.World));
        s.Register(new WeatherSystem(s.World));
        s.RegisterPerDimension(world => new BlockDigSystem(world));
        s.RegisterPerDimension(world => new BlockEditSystem(s.Players, world, s.Durability, s.BlockPolicies, s.Events));
        // Right after edits: a bucket is a block edit with its own item rules; the water it pours flows in block-update below.
        s.RegisterPerDimension(world => new BucketSystem(world, s.Players, s.Buckets, s.BlockPolicies, s.Events, s.Durability, s.Spawner));
        s.RegisterPerDimension(world => new ItemUseSystem(
            world, s.Players, s.ItemPalette, s.EnvironmentPolicies, s.Entities,
            entities.Projectiles, entities.Transients, entities.Bodies, s.Spawner));
        // After the held-action step that submits a bow's draw and release (ADR §401).
        s.RegisterPerDimension(world => new RangedWeaponSystem(
            world, s.Players, s.ItemPalette, s.EnvironmentPolicies, entities.Projectiles, entities.Transients, entities.Bodies));
        s.RegisterPerDimension(world =>
        {
            var gravity = new GravitySystem(world, s.Players, s.EnvironmentPolicies);
            _gravities.Add(gravity);
            return gravity;
        });
        // After edits and gravity: reacts to everything they wrote this tick (a plant whose soil was just dug, a door without ground).
        var blockUpdates = new Dictionary<World.World, BlockUpdateSystem>();
        s.RegisterPerDimension(world => blockUpdates[world] = new BlockUpdateSystem(world, s.Players, s.EnvironmentPolicies));
        // Right after the block updates of its own dimension: it learns its components from the cells they fanned out (ADR §407).
        s.RegisterPerDimension(world =>
            new Gameplay.WorldInteraction.Redstone.RedstoneSystem(world, blockUpdates[world], s.EnvironmentPolicies));
        s.RegisterPerDimension(world => new RandomTickSystem(world, RandomTickBehaviors.Default(), s.EnvironmentPolicies));
        s.RegisterPerDimension(world => new FloorDropSystem(world));
        s.RegisterPerDimension(world => new ExperienceOrbSystem(world));
        s.RegisterPerDimension(world => new InventorySystem(s.Players, world, s.Recipes, s.Creative, s.ContainerPolicies));
        s.RegisterPerDimension(world => new BrewingStandSystem(world, s.Brewing));
        s.RegisterPerDimension(world => new FurnaceSystem(world, s.FurnaceRecipes, s.FurnaceFuels, s.EnvironmentPolicies));
        s.RegisterPerDimension(world => new CampfireSystem(world, s.Players, s.FurnaceRecipes));
        // After Inventory: eating also mutates the held stack and must land before Equipment diffs it.
        s.Register(new HungerSystem(s.ItemPalette, s.Players));
        // After movement and hunger: judges where the player ended up this tick (breath, lava).
        s.Register(new EffectSystem(entities.Bodies, s.Gate)); // players and mobs alike (ADR §191)
        // Inventory/blocks may change the selected held stack; replicate the final same-tick state.
        s.Register(new EquipmentSystem());
        s.Register(new JoinSystem());
        // Before the chunk stream: a player who crosses this tick is streamed by its new dimension's instance (ADR §303).
        s.Register(new Gameplay.WorldInteraction.Portals.PortalSystem(s.EnvironmentPolicies));
        s.RegisterPerDimension(world => new ChunkStreamSystem(world, s.Diagnostics.Worldgen));
        s.RegisterPerDimension(world => new ChunkResidencySystem(world, s.ChunkResidencySweepIntervalTicks));
        // Last: a departure is announced only after everything this tick that finishes a departed player's work has run.
        s.Register(new PresenceSystem(s.Players, s.Events));
    }
}
