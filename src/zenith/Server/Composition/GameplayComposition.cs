using Zenith.Event;
using Zenith.Gameplay.Policy;
using Zenith.Gameplay.Permissions;
using Zenith.Diagnostics;
using Zenith.Ecs;
using Zenith.Gameplay.Entities;
using Zenith.Gameplay.Inventory;
using Zenith.Gameplay.Runtime;
using Zenith.Gameplay.Survival;
using Zenith.Gameplay.WorldInteraction;
using Zenith.Gameplay.WorldInteraction.Fluids;
using Zenith.Player;
using Zenith.World;

namespace Zenith.Server.Composition;

/// <summary>
/// Everything a gameplay module may depend on, built once by the composition root. Modules take this one object instead of a
/// growing parameter list, and anything several modules share (the spatial index, the mob spawner, the entity stores) lives
/// here, created before any module runs, so no module depends on another having run first for an object to exist.
/// </summary>
sealed record ServerServices(
    GameLoop Loop,
    ServerRuntimeDiagnostics Diagnostics,
    PlayerManager Players,
    World.World World,
    ItemPalette ItemPalette,
    RecipeRegistry Recipes,
    ItemDurability Durability,
    CreativeCatalog Creative,
    EntityRuntime Entities,
    PlayerSpatialIndex PlayerSpatial,
    MobSpawner Spawner,
    AuthorityGate Gate,
    EventBus Events,
    BlockEditPolicies BlockPolicies,
    ContainerAccessPolicies ContainerPolicies,
    EnvironmentChangePolicies EnvironmentPolicies,
    int ChunkResidencySweepIntervalTicks,
    BrewingRecipeRegistry Brewing,
    MovementAllowancePolicy MovementAllowance,
    BucketItems Buckets,
    FurnaceRecipes FurnaceRecipes,
    FurnaceFuels FurnaceFuels,
    Zenith.Gameplay.Commands.CommandRuntime Commands)
{
    /// <summary>
    /// When set, every <see cref="Register"/> runs its system with only the players of this dimension (ADR §301): the entity module
    /// registers under the overworld, where its actors live. Set with <c>with</c> for one module; the composition's own copy has none.
    /// </summary>
    public World.World? Scope { get; init; }

    /// <summary>
    /// Registers <paramref name="system"/> on the loop under the timing name its class declares with <see cref="GameSystemAttribute"/>,
    /// scoped to <see cref="Scope"/> when there is one.
    /// </summary>
    public void Register(IGameSystem system)
    {
        if (Scope is { } scope) RegisterScoped(system, scope);
        else RegisterUnscoped(system);
    }

    /// <summary>Registers <paramref name="system"/> for every online player, whatever <see cref="Scope"/> says.</summary>
    public void RegisterUnscoped(IGameSystem system) => Loop.Register(system, Diagnostics.System(NameOf(system)));

    /// <summary>
    /// Registers one instance of a world system per dimension of the level, the overworld first, each ticked with only the players
    /// standing in its dimension (ADR §301). The instances sit together, so the module's order holds within every dimension.
    /// </summary>
    public void RegisterPerDimension<T>(Func<World.World, T> create) where T : IGameSystem
    {
        foreach (var dimension in World.Level.Dimensions)
            RegisterScoped(create(dimension), dimension);
    }

    /// <summary>
    /// The instances of one system share its timing (the diagnostics layout has one metric per system class): a sample is one
    /// dimension's tick of it.
    /// </summary>
    private void RegisterScoped(IGameSystem system, World.World dimension) =>
        Loop.Register(new DimensionScopedSystem(system, dimension), Diagnostics.System(NameOf(system)));

    private static string NameOf(IGameSystem system) =>
        GameSystemAttribute.NameOf(system.GetType())
        ?? throw new InvalidOperationException($"{system.GetType().Name} is registered as a game system but has no [GameSystem(\"name\")].");
}

/// <summary>
/// What <see cref="EntityModule"/> builds that <see cref="WorldModule"/> needs (thrown potions, tipped arrows, splashed water reach
/// mobs through them). Handed over as a value by <see cref="GameplayComposition.Register"/>, so the dependency between the two modules
/// is a constructor parameter and not a property set halfway through composition (ADR §182).
/// </summary>
sealed record EntityModuleOutputs(
    ProjectileSystem Projectiles,
    ITransientActorSpawner Transients,
    LivingBodies Bodies);

/// <summary>
/// The gameplay modules in the order they run each tick. Registration order is execution order, so the order here is a behaviour, and
/// every constraint is written next to the module that has it:
/// <list type="number">
/// <item><see cref="PlayerInputModule"/>: movement first, so sneak and pose are applied before anything that reads them (placing,
/// opening a chest), and the spatial index is rebuilt from this tick's poses before any later system queries it.</item>
/// <item><see cref="EntityModule"/>: mobs, projectiles, spawning. After player input (they react to this tick's player poses), before
/// world edits.</item>
/// <item><see cref="WorldModule"/>: blocks, inventory, survival, streaming. Chunk streaming is last: it publishes what the earlier
/// systems changed this tick.</item>
/// </list>
/// <c>GameplayCompositionTests</c> pins the resulting system order, so reordering this list (or a module's body) is a visible,
/// reviewed change and not an accident.
/// </summary>
static class GameplayComposition
{
    /// <summary>Registers every module in order and returns the world module, which owns the one system shutdown must reach (gravity).</summary>
    public static WorldModule Register(ServerServices services)
    {
        Run(PlayerInputModule.Name, () => PlayerInputModule.Register(services));
        // Actors live in the overworld (ADR §301): the entity systems see, target and replicate to its players only.
        var entities = Run(EntityModule.Name, () => EntityModule.Register(services with { Scope = services.World.Level.Overworld }));
        var world = new WorldModule(entities);
        Run(WorldModule.Name, () => world.Register(services));

        // Composition is over: no module may add a policy once the loop runs.
        services.BlockPolicies.Freeze();
        services.ContainerPolicies.Freeze();
        services.EnvironmentPolicies.Freeze();
        return world;
    }

    private static void Run(string module, Action register) => Run(module, () => { register(); return true; });

    private static T Run<T>(string module, Func<T> register)
    {
        try { return register(); }
        catch (Exception ex)
        {
            throw new InvalidOperationException($"Startup gameplay module '{module}' failed: {ex.Message}", ex);
        }
    }
}
