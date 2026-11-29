using Zenith.Gameplay.Entities;

namespace Zenith.Ecs;

/// <summary>
/// Phase XXI — Projectile's feature-specific ECS state: owner attribution, pure-age lifetime, and behaviour config.
/// Deliberately NOT sharing <see cref="DespawnTracking"/> (that family is visibility-reset;
/// Projectile's age is unconditional — see docs/entities.md §7, "Do NOT create fake universal
/// components"). Projectile also has no <see cref="HealthComponent"/> at all — it deals damage,
/// never takes it, proving damageable-actor-shaped data was never the ECS's actual
/// boundary (see docs/history/phases/phase-xxi-ecs-foundation-findings.md).
/// </summary>
struct ProjectileState
{
    public long OwnerRuntimeId;
    public ulong AgeTicks;
    public ProjectileConfig Config;

    /// <summary>Burning (ADR §189): launched alight (a flame bow) or caught fire flying through fire or lava; water puts it out.</summary>
    public bool OnFire;
}
