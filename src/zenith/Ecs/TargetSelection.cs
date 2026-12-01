namespace Zenith.Ecs;

/// <summary>
/// A mob's chosen target and the two counters its target choice keeps (ADR §228), held in the species' own state component:
/// <list type="bullet">
/// <item><see cref="PlayerRuntimeId"/>: the player being chased, or none;</item>
/// <item><see cref="UnseenTicks"/>: consecutive ticks the target has been out of sight;</item>
/// <item><see cref="ReselectTicks"/>: ticks since the last look for a nearer target.</item>
/// </list>
/// <c>MobTargetSelector</c> is its only writer.
/// </summary>
struct TargetSelection
{
    public long? PlayerRuntimeId;
    public int UnseenTicks;
    public int ReselectTicks;
}
