using Zenith.Ecs;

using Zenith.Gameplay.Survival;
namespace Zenith.Gameplay.Entities;

/// <summary>
/// Phase XXII — the ECS-native damage dispatch seam. Replaces the Phase XXI two-branch
/// <c>if (_zombies.Owns(id)) ... else if (_minecarts.Owns(id)) ...</c> chain in
/// <c>ProjectileSystem</c>, which was explicitly documented as acceptable only until a third
/// ECS-damageable category arrived — Cow/Skeleton/Spider's migration this phase crossed that bar
/// (five ECS-damageable species now, not two).
///
/// This is NOT a generic event bus. It is a fixed list, built once at composition-root time: each
/// migrated system registers a narrow <c>(Owns, TryApplyDamage)</c> pair for itself — one line per
/// species, visible at startup, not runtime pub/sub, reflection, or dynamic discovery. Finding
/// *candidate* targets remains capability-based (<c>ProjectileSystem.FindHitDamageableActor</c>
/// still queries by <c>HealthComponent</c>+<c>Position</c> presence, unchanged); this only replaces
/// "which system's <c>TryApplyDamage</c> do I call for this entity" — a lookup that must stay
/// feature-owned because death consequences (loot item, dismount, knockback, ...) differ per
/// species and were never going to be absorbed into the ECS itself.
/// </summary>
sealed class DamageDispatch(EntityRuntime? stores = null)
{
    private readonly List<(Func<EntityId, bool> Owns, Func<EntityId, DamageSource, float, IReadOnlyList<Player.Player>, ulong, bool> TryApplyDamage)> _handlers = [];

    public void Register(
        Func<EntityId, bool> owns,
        Func<EntityId, DamageSource, float, IReadOnlyList<Player.Player>, ulong, bool> tryApplyDamage) =>
        _handlers.Add((owns, tryApplyDamage));

    public void Register(IDamageableSpecies species) => Register(species.Owns, species.TryApplyDamage);

    /// <summary>
    /// A hit on the mob <paramref name="id"/> (ADR §191): the body stages every living thing shares run first (fire immunity, Resistance,
    /// from the mob's <see cref="Body"/> in <paramref name="stores"/>), then whichever registered species owns the mob applies what is left
    /// and reacts (loot, knockback, anger). Returns whether it was applied and what each stage did.
    /// </summary>
    public MobDamageResult Apply(EntityId id, DamageSource source, float amount, IReadOnlyList<Player.Player> online, ulong currentTick)
    {
        var breakdown = new DamageBreakdown(amount);
        foreach (var (owns, tryApplyDamage) in _handlers)
        {
            if (!owns(id)) continue;
            return new MobDamageResult(Staged(stores, id, source, amount, online, currentTick, tryApplyDamage, breakdown), breakdown);
        }
        return new MobDamageResult(false, breakdown);
    }

    /// <summary>
    /// A hit on the mob <paramref name="id"/> through the stages a mob's hit goes through (ADR §225), then the species'
    /// <paramref name="tryApplyDamage"/> with what is left. Every road a mob is hurt by takes it: <see cref="Apply"/>, and a player's melee
    /// (ADR §226), which used to call the species directly and skip the stages.
    /// </summary>
    public static bool Staged(
        EntityRuntime? stores, EntityId id, DamageSource source, float amount, IReadOnlyList<Player.Player> online, ulong currentTick,
        Func<EntityId, DamageSource, float, IReadOnlyList<Player.Player>, ulong, bool> tryApplyDamage, DamageBreakdown? breakdown = null)
    {
        if (stores is not null && stores.TryGetBody(id, out var body))
        {
            var staged = DamageStages.Run(new DamageHit(body, null, source, null, currentTick), amount, breakdown ?? new DamageBreakdown(amount));
            if (staged.Verdict != DamageVerdict.Continue) return false;
            amount = staged.Amount;
        }
        return tryApplyDamage(id, source, amount, online, currentTick);
    }

    /// <summary>As <see cref="Apply"/>, for callers that only need to know whether the hit landed.</summary>
    public bool TryApplyDamage(EntityId id, DamageSource source, float amount, IReadOnlyList<Player.Player> online, ulong currentTick) =>
        Apply(id, source, amount, online, currentTick).Applied;
}
