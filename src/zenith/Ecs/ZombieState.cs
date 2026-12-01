namespace Zenith.Ecs;

/// <summary>
/// Phase XXI — Zombie's feature-specific ECS state: exactly the two fields that don't fit a
/// shared component (retained target identity, melee cooldown). Position/Health/Velocity/
/// ActorIdentity/DespawnTracking are all shared components on the same <see cref="EntityId"/> —
/// see docs/history/phases/phase-xxi-ecs-foundation-findings.md for why this split, not a monolithic
/// <c>ZombieComponent</c> holding everything.
/// </summary>
struct ZombieState
{
    /// <summary>The chosen target and its counters (ADR §228).</summary>
    public TargetSelection Target;
}
