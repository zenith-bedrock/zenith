using Zenith.Gameplay.WorldInteraction.Fluids;
using Zenith.Gameplay.Entities;
using Zenith.Event;
using Zenith.Diagnostics;
using Zenith.Gameplay.Runtime;
using Zenith.Gameplay.Commands;
using Zenith.Gameplay.Permissions;
using Zenith.Gameplay.Policy;
using Zenith.Server.Composition;
using Zenith.Player;
using Zenith.Logging;
using Zenith.World;
using Zenith.Gameplay.Inventory;

namespace Zenith.Server;

/// <summary>
/// Bundle explícito das dependências centrais do servidor. Passado por construtor pra quem
/// precisar delas, em vez de singleton global.
/// </summary>
class ServerContext
{
    public ILogger Logger { get; }
    public PlayerManager PlayerManager { get; }
    public EventBus EventBus { get; }
    public GameClock Clock { get; }
    public World.World World { get; }
    public ServerConfig Config { get; }
    public BlockPalette BlockPalette { get; }
    public IBlockRegistry BlockRegistry { get; }
    public ItemPalette ItemPalette { get; }
    public RecipeRegistry Recipes { get; }
    public BrewingRecipeRegistry Brewing { get; }
    public BucketItems Buckets { get; }
    public ItemDurability Durability { get; }
    public CreativeCatalog Creative { get; }
    public PermissionAuthority Permissions { get; }
    public AuthorityGate Gate { get; }
    public BlockEditPolicies BlockPolicies { get; }
    public ContainerAccessPolicies ContainerPolicies { get; }
    public EnvironmentChangePolicies EnvironmentPolicies { get; }
    public CommandRuntime Commands { get; }
    public Zenith.Modules.Protect.ProtectModule Protect { get; }
    public ServerRuntimeDiagnostics Diagnostics { get; }

    public ServerContext(
        ILogger logger,
        PlayerManager playerManager,
        EventBus eventBus,
        GameClock clock,
        World.World world,
        ServerConfig config,
        BlockPalette blockPalette,
        ItemPalette itemPalette,
        RecipeRegistry recipes,
        ItemDurability durability,
        CreativeCatalog creative,
        ServerRuntimeDiagnostics? diagnostics = null,
        MobSpawner? spawner = null,
        PermissionAuthority? permissions = null,
        BlockEditPolicies? blockPolicies = null,
        ContainerAccessPolicies? containerPolicies = null,
        EnvironmentChangePolicies? environmentPolicies = null,
        Zenith.Modules.Protect.ProtectModule? protect = null,
        BrewingRecipeRegistry? brewing = null)
    {
        Logger = logger;
        PlayerManager = playerManager;
        EventBus = eventBus;
        Clock = clock;
        World = world;
        Config = config;
        BlockPalette = blockPalette;
        BlockRegistry = new BlockRegistry();
        ItemPalette = itemPalette;
        Recipes = recipes;
        Brewing = brewing ?? BrewingRecipeRegistry.CreateDefault(itemPalette);
        Buckets = new BucketItems(itemPalette);
        Durability = durability;
        Creative = creative;
        Diagnostics = diagnostics ?? new ServerRuntimeDiagnostics();
        Permissions = permissions ?? PermissionsComposition.Create(config);
        Gate = new AuthorityGate(Permissions, playerManager);
        BlockPolicies = blockPolicies ?? PermissionsComposition.CreateBlockPolicies(Permissions, logger);
        ContainerPolicies = containerPolicies ?? PermissionsComposition.CreateContainerPolicies(Permissions, logger);
        EnvironmentPolicies = environmentPolicies ?? PermissionsComposition.CreateEnvironmentPolicies(world.Rules, logger);
        // Internal modules compose here, before the policy sets and the command catalog freeze.
        Protect = protect ?? Zenith.Modules.Protect.ProtectModule.Compose(Permissions, BlockPolicies, ContainerPolicies, EnvironmentPolicies);
        Commands = new CommandRuntime(
            playerManager, Permissions, new DiagnosticsInvestigation(Diagnostics.Runtime, Diagnostics.Incidents), world.Rules, spawner,
            contributions: [Protect.Command], difficulty: world.Difficulty, weather: world.Weather);
    }
}
