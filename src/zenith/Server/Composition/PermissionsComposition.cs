using Zenith.Gameplay.Permissions;
using Zenith.Gameplay.Policy;

namespace Zenith.Server.Composition;

/// <summary>Builds the server's permission authority: the built-in nodes, frozen, plus the policy the configuration describes.</summary>
static class PermissionsComposition
{
    /// <summary>
    /// The file <c>/op</c> and <c>/deop</c> keep their changes in (ADR §214): beside the world data, in the same data root the world uses.
    /// Null when the server has no data root (an in-memory world), where those changes last until restart.
    /// </summary>
    public static OperatorStore? CreateOperatorStore(ServerConfig config) =>
        ZenithServer.ResolveWorldDataRoot(config.World.Path) is { } root
            ? new OperatorStore(Path.Combine(root, OperatorStore.FileName))
            : null;

    /// <param name="operators">Where runtime operator changes are kept; null keeps them in memory (tests).</param>
    public static PermissionAuthority Create(ServerConfig config, OperatorStore? operators = null)
    {
        var registry = new PermissionRegistry();
        PermissionNodes.RegisterBuiltIns(registry);
        Zenith.Modules.Protect.ProtectNodes.Register(registry);
        registry.Freeze();
        return new PermissionAuthority(registry, PermissionPolicy.Create(
            registry,
            config.Permissions.Operators,
            config.Permissions.Grants,
            config.Permissions.Denies,
            config.Permissions.TrustSelfAsserted), operators);
    }

    /// <summary>The policies every player block edit passes through, permission first; modules add theirs during composition.</summary>
    public static BlockEditPolicies CreateBlockPolicies(PermissionAuthority permissions, Zenith.Logging.ILogger? logger)
    {
        var policies = new BlockEditPolicies(logger);
        policies.Register(new PermissionBlockEditPolicy(permissions));
        return policies;
    }

    /// <summary>
    /// The policies every environment-driven change passes through. The one built in is the world's <c>doFireTick</c> rule (there is
    /// no actor to check); modules add theirs.
    /// </summary>
    public static EnvironmentChangePolicies CreateEnvironmentPolicies(Zenith.Rulebook.GameRules rules, Zenith.Logging.ILogger? logger)
    {
        var policies = new EnvironmentChangePolicies(logger);
        policies.Register(new FireTickRulePolicy(rules));
        return policies;
    }

    /// <summary>The policies every container open/transfer passes through, permission first; modules add theirs during composition.</summary>
    public static ContainerAccessPolicies CreateContainerPolicies(PermissionAuthority permissions, Zenith.Logging.ILogger? logger)
    {
        var policies = new ContainerAccessPolicies(logger);
        policies.Register(new PermissionContainerAccessPolicy(permissions));
        return policies;
    }
}
