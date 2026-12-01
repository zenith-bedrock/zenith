using Zenith.Gameplay.Permissions;
using Zenith.Gameplay.Policy;
using Zenith.Gameplay.Modules;
using Zenith.Modules.Protect;
using Zenith.Player;

namespace Zenith.Server.Composition;

/// <summary>
/// Who may do what, and what may veto it: the permission authority, the gate over it, the three policy sets and the modules that add
/// their vetoes. Built in one place (ADR §182), by the server at boot and by <see cref="ServerContext"/> for tests and benchmarks, so
/// a built-in policy is added once and reaches both. The policy sets are frozen later, when gameplay composition ends.
/// </summary>
sealed record ServerAuthority(
    PermissionAuthority Permissions,
    AuthorityGate Gate,
    BlockEditPolicies BlockPolicies,
    ContainerAccessPolicies ContainerPolicies,
    EnvironmentChangePolicies EnvironmentPolicies,
    ProtectModule Protect)
{
    /// <param name="moduleState">Where internal modules keep their state; null keeps it in memory only (tests).</param>
    public static ServerAuthority Create(
        ServerConfig config, World.World world, PlayerManager players, Zenith.Logging.ILogger? logger,
        IModuleStateStore? moduleState = null)
    {
        var permissions = PermissionsComposition.Create(config, PermissionsComposition.CreateOperatorStore(config));
        var blocks = PermissionsComposition.CreateBlockPolicies(permissions, logger);
        var containers = PermissionsComposition.CreateContainerPolicies(permissions, logger);
        var environment = PermissionsComposition.CreateEnvironmentPolicies(world.Level.Rules, logger);
        // Internal modules add their vetoes now, before gameplay composition freezes the sets.
        var protect = ProtectModule.Compose(permissions, blocks, containers, environment, moduleState);
        return new ServerAuthority(permissions, new AuthorityGate(permissions, players), blocks, containers, environment, protect);
    }
}
