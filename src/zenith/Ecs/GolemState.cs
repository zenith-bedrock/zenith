namespace Zenith.Ecs;

/// <summary>
/// Golem's feature-specific state: the provoked-target retention (re-evaluated every tick against <c>Player.LastVillagerAttack</c>
/// rather than a plain proximity scan). GolemSystem-owned; no meaning outside it.
/// </summary>
struct GolemState
{
    public long? TargetPlayerRuntimeId;
}
