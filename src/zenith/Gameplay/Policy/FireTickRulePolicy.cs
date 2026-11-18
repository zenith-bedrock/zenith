using Zenith.Rulebook;

namespace Zenith.Gameplay.Policy;

/// <summary>
/// The <c>doFireTick</c> game rule as an environment veto: while it is <c>false</c> fire neither spreads, burns out, nor starts on
/// its own (lava ignition, lightning). Every writer of <see cref="EnvironmentCause.Fire"/> already asks the policies, so one veto
/// covers all of them; a player lighting a fire is not an environment change and is untouched. Read per proposal, so a
/// <c>/gamerule</c> change applies on the next tick.
/// </summary>
sealed class FireTickRulePolicy(GameRules rules) : IEnvironmentChangePolicy
{
    private static readonly PolicyDecision Denied = PolicyDecision.Deny("doFireTick is false.");

    public PolicyDecision Evaluate(in EnvironmentChangeProposal proposal) =>
        proposal.Cause == EnvironmentCause.Fire && !rules.DoFireTick ? Denied : PolicyDecision.Allow;
}
