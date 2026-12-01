namespace Zenith.Gameplay.Survival;

/// <summary>One stage of the damage pipeline: the amount that came in and the amount that left.</summary>
internal readonly record struct DamageStep(string Stage, float Before, float After);

/// <summary>
/// What each stage of the pipeline did to one hit (PocketMine's event modifiers, typed): in the order they ran. A test asserts a stage, and an
/// observer can read why a hit was 3 and not 5.
/// </summary>
internal sealed class DamageBreakdown(float initial)
{
    private readonly List<DamageStep> _steps = [];

    public float Initial { get; } = initial;
    public IReadOnlyList<DamageStep> Steps => _steps;

    /// <summary>What the absorption shield took of the hit.</summary>
    public float Absorbed { get; set; }

    public float Final => _steps.Count == 0 ? Initial : _steps[^1].After;

    public void Add(string stage, float before, float after) => _steps.Add(new DamageStep(stage, before, after));

    public DamageStep? Of(string stage) => _steps.Cast<DamageStep?>().FirstOrDefault(s => s!.Value.Stage == stage);
}

/// <summary>The stage names of <see cref="DamageBreakdown"/>, in pipeline order.</summary>
internal static class DamageStage
{
    public const string Gate = "gate";
    public const string Difficulty = "difficulty";
    public const string FireImmunity = "fire-immunity";
    public const string Shield = "shield";
    public const string Armor = "armor";
    public const string Protection = "protection";
    public const string Resistance = "resistance";
    public const string Totem = "totem";
    public const string Absorption = "absorption";
}

/// <summary>A hit on a mob: whether its species took it, and what each stage did (ADR §191).</summary>
internal readonly record struct MobDamageResult(bool Applied, DamageBreakdown Breakdown);
