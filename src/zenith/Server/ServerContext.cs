using Zenith.Session;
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
/// Explicit bundle of the server's shared dependencies, handed by constructor to whoever needs them instead of a global singleton. It
/// is a projection of what <see cref="ServerRuntime.Compose"/> built: its constructor only assigns (ADR §184).
/// </summary>
class ServerContext
{
    public ILogger Logger { get; }
    public PlayerManager PlayerManager { get; }
    public EventBus EventBus { get; }
    public GameClock Clock { get; }
    public World.World World { get; }

    /// <summary>The level: game rules, difficulty and weather (ADR §192).</summary>
    public World.Level Level => World.Level;
    public ServerConfig Config { get; }
    public BlockPalette BlockPalette { get; }
    public ItemPalette ItemPalette { get; }
    public RecipeRegistry Recipes { get; }
    public BrewingRecipeRegistry Brewing { get; }
    public BucketItems Buckets { get; }
    public ItemDurability Durability { get; }
    public CreativeCatalog Creative { get; }
    /// <summary>The join packets that carry vanilla data, the same for every player (ADR §185).</summary>
    public Zenith.Packets.JoinData JoinData { get; }

    /// <summary>The join packets every client is sent unchanged, encoded at boot (ADR §190).</summary>
    public Zenith.Protocol.JoinPackets JoinPackets { get; }
    public PermissionAuthority Permissions { get; }
    public AuthorityGate Gate { get; }
    public BlockEditPolicies BlockPolicies { get; }
    public ContainerAccessPolicies ContainerPolicies { get; }
    public EnvironmentChangePolicies EnvironmentPolicies { get; }
    public CommandRuntime Commands { get; }
    public Zenith.Modules.Protect.ProtectModule Protect { get; }
    public ServerRuntimeDiagnostics Diagnostics { get; }

    /// <summary>The one Franchise signing-key source (ADR §198), shared by the RakNet login and the NetherNet verifier.</summary>
    public FranchiseKeyService FranchiseKeys { get; }

    public ServerContext(
        ILogger logger,
        PlayerManager playerManager,
        EventBus eventBus,
        GameClock clock,
        World.World world,
        ServerConfig config,
        ServerResources resources,
        ServerAuthority authority,
        BucketItems buckets,
        CommandRuntime commands,
        ServerRuntimeDiagnostics diagnostics,
        FranchiseKeyService franchiseKeys)
    {
        FranchiseKeys = franchiseKeys;
        Logger = logger;
        PlayerManager = playerManager;
        EventBus = eventBus;
        Clock = clock;
        World = world;
        Config = config;
        BlockPalette = resources.Blocks;
        ItemPalette = resources.Items;
        Recipes = resources.Recipes;
        Brewing = resources.Brewing;
        Durability = resources.Durability;
        Creative = resources.Creative;
        JoinData = resources.JoinData;
        JoinPackets = resources.JoinPackets;
        Buckets = buckets;
        Diagnostics = diagnostics;
        Permissions = authority.Permissions;
        Gate = authority.Gate;
        BlockPolicies = authority.BlockPolicies;
        ContainerPolicies = authority.ContainerPolicies;
        EnvironmentPolicies = authority.EnvironmentPolicies;
        Protect = authority.Protect;
        Commands = commands;
    }
}
