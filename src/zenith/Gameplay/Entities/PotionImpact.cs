using Zenith.Gameplay.Policy;
using Zenith.Gameplay.Survival;
using Zenith.Player;

namespace Zenith.Gameplay.Entities;

/// <summary>
/// What a potion projectile does when it lands (ADR §193), read from the potion it carries (<see cref="ProjectileHit.Potion"/>): a tipped
/// arrow gives its effects to what it hit, a splash bottle to every body in reach (water douses fire instead), a lingering bottle leaves a
/// cloud. One handler per kind, made once, shared by every shot.
/// </summary>
sealed class PotionImpact
{
    public PotionImpact(World.World world, EnvironmentChangePolicies policies, PlayerManager players, LivingBodies bodies, ITransientActorSpawner transients)
    {
        OnTippedArrow = hit =>
        {
            if (hit.Potion is not { } potion) return;
            foreach (var spec in potion.Effects)
            {
                var ticks = EffectTable.Default.Of(spec.Type).Instant is not null ? 0 : Math.Max(1, spec.DurationTicks / 8);
                if (hit.HitPlayer is { } targetPlayer)
                    EffectSystem.Give(targetPlayer, players, spec.Type, spec.Amplifier, ticks, hit.CurrentTick, hit.Online);
                else if (hit.HitActor is { } targetActor)
                    EffectSystem.Give(bodies.Mob(targetActor), spec.Type, spec.Amplifier, ticks, hit.CurrentTick, hit.Online);
            }
        };
        OnSplash = hit =>
        {
            if (hit.Potion is not { } potion) return;
            if (potion.Id == PotionTable.WaterId) PotionSplash.DouseFire(in hit, world, policies, bodies);
            else if (potion.Effects.Count > 0) PotionSplash.ApplyEffects(in hit, potion.Effects, players, bodies.Stores, bodies);
        };
        OnLingering = hit =>
        {
            if (hit.Potion is not { } potion) return;
            if (potion.Id == PotionTable.WaterId) PotionSplash.DouseFire(in hit, world, policies, bodies);
            else if (potion.Effects.Count > 0) transients.SpawnAreaEffectCloud(hit.X, hit.Y, hit.Z, potion.Effects, hit.Online);
        };
    }

    public Action<ProjectileHit> OnTippedArrow { get; }
    public Action<ProjectileHit> OnSplash { get; }
    public Action<ProjectileHit> OnLingering { get; }
}
