namespace Zenith.Ecs;

/// <summary>Phase XXII — Skeleton's feature-specific state: ranged-attack cooldown, and its chosen target (ADR §228).</summary>
struct SkeletonState
{
    public TargetSelection Target;
    public ulong NextShotTick;
}
