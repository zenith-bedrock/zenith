namespace Zenith.Ecs;

/// <summary>
/// Phase XXII — Skeleton's feature-specific state: ranged-attack cooldown, its chosen target (ADR §228), and how many ticks in a row it
/// has seen that target, which decides whether it stands or follows (ADR §229).
/// </summary>
struct SkeletonState
{
    public TargetSelection Target;
    public ulong NextShotTick;
    public int SeenTicks;
}
