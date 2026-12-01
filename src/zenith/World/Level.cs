using Zenith.Rulebook;

namespace Zenith.World;

/// <summary>
/// The level (ADR §192): what holds for the whole save, whatever dimension a player is in. That is its game rules, its difficulty and its
/// weather, and its dimensions: a <see cref="World"/> per BDS dimension id (ADR §301). It mirrors BDS: <c>Level::getDimension(id)</c> and
/// <c>Dimension::getLevel()</c>. A <see cref="World"/> is one dimension and knows its level; level-wide state is never a dimension's.
/// </summary>
sealed class Level
{
    private readonly World?[] _dimensions = new World?[3];

    /// <summary>Game rules (defaults from the stock BDS capture, restored from storage at boot).</summary>
    public GameRules Rules { get; } = GameRuleDefaults.Create();

    /// <summary>Difficulty: Normal until set, restored from storage at boot.</summary>
    public DifficultySetting Difficulty { get; } = new();

    /// <summary>Rain and thunder; restored from storage at boot. Only the overworld's sky shows it.</summary>
    public WeatherState Weather { get; } = new();

    /// <summary>The overworld: every level has one, made first.</summary>
    public World Overworld => _dimensions[Dimension.OverworldWireId] ?? throw new InvalidOperationException("This level has no overworld yet.");

    /// <summary>The Nether, or null when this level was made without one (a test, a tool).</summary>
    public World? Nether => _dimensions[Dimension.NetherWireId];

    /// <summary>The End, or null when this level was made without one.</summary>
    public World? End => _dimensions[Dimension.EndWireId];

    /// <summary>The level's dimensions, the overworld first.</summary>
    public IEnumerable<World> Dimensions
    {
        get
        {
            foreach (var dimension in _dimensions)
                if (dimension is not null) yield return dimension;
        }
    }

    /// <summary>The dimension with BDS id <paramref name="dimensionId"/>, or false when this level has none.</summary>
    public bool TryGetDimension(int dimensionId, out World world)
    {
        world = (uint)dimensionId < (uint)_dimensions.Length ? _dimensions[dimensionId]! : null!;
        return world is not null;
    }

    /// <summary>A dimension made for this level joins it: one per dimension id, the overworld before the others.</summary>
    internal void Adopt(World dimension)
    {
        var id = dimension.Dimension.WireId;
        if ((uint)id >= (uint)_dimensions.Length) throw new InvalidOperationException($"Dimension id {id} is not a level dimension.");
        if (_dimensions[id] is not null) throw new InvalidOperationException($"This level already has its {dimension.Dimension.Identifier}.");
        if (id != Dimension.OverworldWireId && _dimensions[Dimension.OverworldWireId] is null)
            throw new InvalidOperationException("A level's overworld is made before its other dimensions.");
        _dimensions[id] = dimension;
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
