using Zenith.Rulebook;

namespace Zenith.World;

/// <summary>
/// The level (ADR §192): what holds for the whole save, whatever dimension a player is in. That is its game rules, its difficulty and its
/// weather, and its dimensions (only the overworld until the Nether and End ADR). It mirrors BDS: <c>Level::getDimension(id)</c> and
/// <c>Dimension::getLevel()</c>. A <see cref="World"/> is one dimension and knows its level; level-wide state is never a dimension's.
/// </summary>
sealed class Level
{
    private World? _overworld;

    /// <summary>Game rules (defaults from the stock BDS capture, restored from storage at boot).</summary>
    public GameRules Rules { get; } = GameRuleDefaults.Create();

    /// <summary>Difficulty: Normal until set, restored from storage at boot.</summary>
    public DifficultySetting Difficulty { get; } = new();

    /// <summary>Rain and thunder; restored from storage at boot. Only the overworld's sky shows it.</summary>
    public WeatherState Weather { get; } = new();

    /// <summary>The overworld, the one dimension so far.</summary>
    public World Overworld => _overworld ?? throw new InvalidOperationException("This level has no overworld yet.");

    /// <summary>A dimension made for this level joins it (the overworld, once).</summary>
    internal void Adopt(World dimension)
    {
        if (_overworld is not null) throw new InvalidOperationException("This level already has its overworld; only the overworld exists so far.");
        _overworld = dimension;
    }

    /// <summary>
    /// Applies the stored game rules (if any) on top of the defaults. Boot only. A stored list that does not decode is reported and ignored
    /// (the defaults stay), never half-applied; rules this build does not know are named.
    /// </summary>
    public void LoadGameRules()
    {
        var blob = Overworld.LoadGameRulesBlob();
        if (blob is null) return;
        List<GameRule> stored;
        try
        {
            stored = GameRuleCodec.FromBytes(blob);
        }
        catch (Exception e) when (e is InvalidDataException or EndOfStreamException or ArgumentException)
        {
            Overworld.Logger?.Warning($"Stored game rules are unreadable ({e.Message}); using the defaults.");
            return;
        }

        Rules.Restore(stored, out var ignored);
        if (ignored.Count > 0)
            Overworld.Logger?.Warning($"Stored game rules ignored (unknown name or changed type): {string.Join(", ", ignored)}.");
    }

    /// <summary>Hands the game rules to the save's write-behind storage.</summary>
    public void PersistGameRules() => Overworld.PersistGameRulesBlob(GameRuleCodec.ToBytes(Rules.Snapshot));
}
