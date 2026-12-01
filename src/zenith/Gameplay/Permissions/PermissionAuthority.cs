namespace Zenith.Gameplay.Permissions;

/// <summary>Why a permission check came out the way it did. Useful for logs and tests; callers normally only need <see cref="PermissionAuthority.Has"/>.</summary>
enum PermissionDecision
{
    Granted,
    GrantedByDefault,
    GrantedAsOperator,
    DeniedUnknownNode,
    DeniedExplicit,
    DeniedByDefault,
    DeniedNotOperator
}

/// <summary>
/// Answers "may this principal do this?". Precedence: unknown node denies; an explicit deny beats an explicit grant, which beats
/// the node's default. Durable privilege (operator status, grants) applies only to identities the policy trusts; denies and
/// <see cref="PermissionDefault.Everyone"/> defaults apply to anyone. Safe to read from any thread; the policy is swapped whole.
/// </summary>
sealed class PermissionAuthority
{
    private readonly PermissionRegistry _registry;
    private readonly OperatorStore? _store;
    private readonly Lock _writers = new();
    private PermissionPolicy _policy;
    private PermissionPolicy _configured;
    private OperatorOverrides _overrides;

    /// <param name="policy">What the configuration describes.</param>
    /// <param name="store">
    /// Where <c>/op</c> and <c>/deop</c> keep their changes over the configured operators (ADR §214); they are loaded now and merged into
    /// the policy. Null keeps them in memory, until restart.
    /// </param>
    public PermissionAuthority(PermissionRegistry registry, PermissionPolicy? policy = null, OperatorStore? store = null)
    {
        ArgumentNullException.ThrowIfNull(registry);
        registry.Freeze();
        _registry = registry;
        _store = store;
        _configured = policy ?? PermissionPolicy.Empty;
        _overrides = store?.Load() ?? OperatorOverrides.None;
        _policy = Merge(_configured, _overrides);
    }

    private static PermissionPolicy Merge(PermissionPolicy configured, OperatorOverrides overrides) =>
        overrides.IsEmpty ? configured : configured.WithOperators(overrides.Apply(configured.Operators));

    /// <summary>Whether <c>/op</c> and <c>/deop</c> changes survive a restart (a data directory exists to keep them in).</summary>
    public bool PersistsOperators => _store is not null;

    public PermissionRegistry Registry => _registry;

    public PermissionPolicy Policy => Volatile.Read(ref _policy);

    /// <summary>
    /// Installs a new policy (reload / grant change). Takes effect for every check made after this returns. What <c>/op</c> and
    /// <c>/deop</c> changed stays applied over it: the given policy stands for the configuration (ADR §214).
    /// </summary>
    public void Replace(PermissionPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(policy);
        lock (_writers)
        {
            _configured = policy;
            Volatile.Write(ref _policy, Merge(policy, _overrides));
        }
    }

    /// <summary>
    /// Makes <paramref name="subject"/> an operator or not, saves the change and installs the new policy (ADR §214). Call it from the
    /// game loop, the only writer of the operator list at runtime. Returns false when nothing changed. When the list cannot be saved
    /// this throws <see cref="IOException"/> or <see cref="UnauthorizedAccessException"/> and the policy is left as it was.
    /// </summary>
    public bool SetOperator(Guid subject, string name, bool isOperator)
    {
        lock (_writers)
        {
            if (Policy.IsOperator(subject) == isOperator) return false;
            var changed = _overrides.With(subject, name, isOperator);
            _store?.Save(changed);
            _overrides = changed;
            Volatile.Write(ref _policy, Merge(_configured, changed));
            return true;
        }
    }

    /// <summary>
    /// Whether <paramref name="principal"/> is an operator: listed in the policy and of a trust that may hold durable privilege. This is
    /// what the client is told its permission level is (StartGame, UpdateAbilities; ADR §211).
    /// </summary>
    public bool IsOperator(in Principal principal)
    {
        var policy = Policy;
        return policy.CanHoldPrivilege(principal.Trust) && policy.IsOperator(principal.Subject);
    }

    public bool Has(in Principal principal, string node) => Evaluate(principal, node) is
        PermissionDecision.Granted or PermissionDecision.GrantedByDefault or PermissionDecision.GrantedAsOperator;

    public PermissionDecision Evaluate(in Principal principal, string node)
    {
        if (!_registry.TryGetDefault(node, out var defaultFor)) return PermissionDecision.DeniedUnknownNode;

        var policy = Policy;
        if (policy.IsDenied(principal.Subject, node)) return PermissionDecision.DeniedExplicit;

        var privileged = policy.CanHoldPrivilege(principal.Trust);
        if (privileged && policy.IsGranted(principal.Subject, node)) return PermissionDecision.Granted;

        return defaultFor switch
        {
            PermissionDefault.Everyone => PermissionDecision.GrantedByDefault,
            PermissionDefault.Operator => privileged && policy.IsOperator(principal.Subject)
                ? PermissionDecision.GrantedAsOperator
                : PermissionDecision.DeniedNotOperator,
            _ => PermissionDecision.DeniedByDefault
        };
    }
}
