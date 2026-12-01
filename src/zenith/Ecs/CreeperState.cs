namespace Zenith.Ecs;

/// <summary>
/// Creeper's feature-specific state: retained target plus its fuse. CreeperSystem-owned; no meaning outside it.
/// </summary>
struct CreeperState
{
    /// <summary>The chosen target and its counters (ADR §228).</summary>
    public TargetSelection Target;
    /// <summary>Whether clients were told the fuse is lit (the count is above zero).</summary>
    public bool IsFusing;
    public bool IsCharged;
    /// <summary>The fuse's count in ticks: up while it swells, down otherwise, exploding at the pack's fuse length (ADR §230).</summary>
    public int Swell;
}
