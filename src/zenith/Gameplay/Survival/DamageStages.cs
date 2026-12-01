using Zenith.Player;
using Zenith.Rulebook;

namespace Zenith.Gameplay.Survival;

/// <summary>Which bodies a damage stage runs for (ADR §225).</summary>
[Flags]
internal enum DamageBodies { Player = 1, Mob = 2, Both = Player | Mob }

/// <summary>
/// What a stage decided about a hit: go on with an amount, refuse it, or end it some other way (a totem saved the player, a shield blocked
/// it, ADR §227).
/// </summary>
internal enum DamageVerdict { Continue, Refused, SavedByTotem, Skip, Blocked }

/// <summary>
/// One hit as the stages see it (ADR §225): the body it lands on, the player when the body is one, the source, and the players online (to
/// tell a mob's hit from a player's); the tick it lands on, and where it comes from when it has a direction (the shield, ADR §227).
/// </summary>
internal readonly record struct DamageHit(
    Body Body, Player.Player? Player, DamageSource Source, PlayerManager? Players, ulong Tick = 0, HitOrigin? Origin = null);

/// <summary>One stage's result: the amount that goes on, and the verdict.</summary>
internal readonly record struct DamageStageResult(float Amount, DamageVerdict Verdict)
{
    public static DamageStageResult Go(float amount) => new(amount, DamageVerdict.Continue);
    public static DamageStageResult Refuse => new(0f, DamageVerdict.Refused);

    /// <summary>The stage does not apply to this hit: the amount goes on and the breakdown does not name the stage.</summary>
    public static DamageStageResult Skip(float amount) => new(amount, DamageVerdict.Skip);
}

/// <summary>A stage of the damage pipeline: its name in the breakdown, the bodies it runs for, and its one decision.</summary>
internal sealed record DamageStageDefinition(string Name, DamageBodies Bodies, Func<DamageHit, float, DamageStageResult> Decide);

/// <summary>
/// The damage pipeline as one ordered list (ADR §225), the same for a player and a mob: each stage runs for the bodies it declares and
/// records itself in the hit's <see cref="DamageBreakdown"/> when it applies to the hit (a stage that does not apply skips, unnamed). What is left goes to the body's owner, which applies it to health (with
/// absorption) and reacts: <see cref="PlayerDamage"/> for a player, the species through <c>DamageDispatch</c> for a mob.
/// A new rule is a new entry here, in its place, not a new branch in either owner.
/// </summary>
internal static class DamageStages
{
    public static readonly IReadOnlyList<DamageStageDefinition> All =
    [
        // Creative players take no damage, except from the void (ADR §73, §40).
        new(DamageStage.Gate, DamageBodies.Player, (hit, amount) =>
            hit.Player!.GameMode == GameMode.Creative && hit.Source.Cause != DamageCause.Void ? DamageStageResult.Refuse : DamageStageResult.Skip(amount)),

        // A mob's melee hit and explosion scale with the difficulty; a projectile does not (its difficulty is its own data), and Peaceful
        // spares the player from mobs. A player's hit is not scaled.
        new(DamageStage.Difficulty, DamageBodies.Player, (hit, amount) =>
        {
            var source = hit.Source;
            if (source.Cause is not (DamageCause.Melee or DamageCause.Projectile or DamageCause.Explosion)) return DamageStageResult.Skip(amount);
            if (source.OwnerRuntimeId is { } owner && hit.Players?.GetByRuntimeId(owner) is not null) return DamageStageResult.Skip(amount);
            var difficulty = hit.Player!.Level.Difficulty.Value;
            var after = source.Cause != DamageCause.Projectile ? DifficultyRules.ScaleMobDamage(difficulty, amount)
                : difficulty == Difficulty.Peaceful ? 0f : amount;
            return after <= 0f ? DamageStageResult.Refuse : DamageStageResult.Go(after);
        }),

        // A fire hit on a body immune to fire is refused (ADR §191).
        new(DamageStage.FireImmunity, DamageBodies.Both, (hit, amount) =>
            hit.Source.Cause.IsFire() && EffectRules.ImmuneToFire(hit.Body) ? DamageStageResult.Refuse : DamageStageResult.Skip(amount)),

        // A raised shield blocks a hit from the front (ADR §227). BDS checks it after difficulty scaling and the invulnerability window,
        // before armour; fire, the only thing fire immunity refuses, has no origin, so the two never meet. A blocked hit ends here: the
        // amount it carries is what the shield took.
        new(DamageStage.Shield, DamageBodies.Player, (hit, amount) =>
            hit.Origin is { } origin && ShieldSystem.Blocks(hit.Player!, origin, hit.Source, amount, hit.Tick)
                ? new DamageStageResult(amount, DamageVerdict.Blocked)
                : DamageStageResult.Skip(amount)),

        // The player's armour: 4% a point, at most 80% (ADR §218).
        new(DamageStage.Armor, DamageBodies.Player, (hit, amount) => DamageStageResult.Go(ArmorMitigation.Apply(hit.Player!, hit.Source, amount))),

        // The armour's protection enchantments, after its points, as BDS's ArmorProtection (ADR §406); a hit no piece protects against
        // skips it.
        new(DamageStage.Protection, DamageBodies.Player, (hit, amount) =>
        {
            var after = EnchantmentEffects.AfterProtection(hit.Player!, hit.Source, amount, Random.Shared);
            return after == amount ? DamageStageResult.Skip(amount) : DamageStageResult.Go(after);
        }),

        // Resistance takes a fifth a level (ADR §191). A mob's hit Resistance shrank to nothing is not applied.
        new(DamageStage.Resistance, DamageBodies.Both, (hit, amount) =>
        {
            var after = EffectRules.AfterResistance(hit.Body, hit.Source, amount);
            return hit.Player is null && after <= 0f ? new DamageStageResult(after, DamageVerdict.Refused) : DamageStageResult.Go(after);
        }),

        // A totem of undying takes a hit that would kill, except the void's (ADR §222).
        new(DamageStage.Totem, DamageBodies.Player, (hit, amount) =>
            hit.Source.Cause != DamageCause.Void && TotemOfUndying.WouldBeFatal(hit.Player!, amount) && TotemOfUndying.TryUse(hit.Player!)
                ? new DamageStageResult(amount, DamageVerdict.SavedByTotem)
                : DamageStageResult.Skip(amount)),
    ];

    /// <summary>Runs every stage that applies to <paramref name="hit"/>'s body, in order, until one ends the hit.</summary>
    public static DamageStageResult Run(in DamageHit hit, float amount, DamageBreakdown breakdown)
    {
        var bodies = hit.Player is null ? DamageBodies.Mob : DamageBodies.Player;
        foreach (var stage in All)
        {
            if ((stage.Bodies & bodies) == 0) continue;
            var result = stage.Decide(hit, amount);
            if (result.Verdict == DamageVerdict.Skip) continue;
            breakdown.Add(stage.Name, amount, result.Verdict is DamageVerdict.Refused or DamageVerdict.Blocked ? 0f : result.Amount);
            if (result.Verdict != DamageVerdict.Continue) return result;
            amount = result.Amount;
        }
        return DamageStageResult.Go(amount);
    }
}
