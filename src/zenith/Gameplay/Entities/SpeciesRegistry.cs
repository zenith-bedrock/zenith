using Zenith.Ecs;

namespace Zenith.Gameplay.Entities;

/// <summary>
/// Every species, registered once at composition (ADR §232), and what the rest of the server asks of a mob by its species:
/// <list type="bullet">
/// <item>by capability, from the species' pack data: aquatic and undead (its <c>minecraft:type_family</c>), what it breathes
/// (<c>minecraft:breathable</c>), whether it shoots (<c>behavior.ranged_attack</c>);</item>
/// <item>by name: its <c>id</c> in <c>mobs.json</c>, the name <c>/summon</c> and the <c>type=</c> selector use.</item>
/// </list>
/// <see cref="Add"/> is the one registration line a species needs: it also registers the species' damage entry, its tick, its
/// <c>/summon</c> spawn and its live count, and checks its damage-sensor events (ADR §193).
/// </summary>
sealed class SpeciesRegistry
{
    /// <summary>The pack family of a species that lives in water (the fish): no hazard touches it.</summary>
    public const string AquaticFamily = "aquatic";

    /// <summary>The pack family of the undead (zombies, husks, skeletons, strays).</summary>
    public const string UndeadFamily = "undead";

    private readonly List<ISpecies> _species = [];
    private readonly Dictionary<string, ISpecies> _byId = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<ISpecies> All => _species;

    /// <summary>A registry of the given species (a test that composes a few systems by hand).</summary>
    public static SpeciesRegistry Of(params ISpecies[] species)
    {
        var registry = new SpeciesRegistry();
        foreach (var one in species) registry.Add(one);
        return registry;
    }

    /// <summary>Registers a species under its <c>mobs.json</c> id; a second species with the same id fails composition.</summary>
    public void Add(ISpecies species)
    {
        ArgumentNullException.ThrowIfNull(species);
        if (!_byId.TryAdd(species.Definition.Id, species))
            throw new InvalidOperationException($"Two species are registered as '{species.Definition.Id}'.");
        _species.Add(species);
    }

    /// <summary>The species registered as <paramref name="id"/>, or null.</summary>
    public ISpecies? Find(string id) => _byId.GetValueOrDefault(id);

    /// <summary>The species that owns the mob, or null (a player, a projectile, a corpse).</summary>
    public ISpecies? SpeciesOf(EntityId id)
    {
        foreach (var species in _species)
            if (species.Owns(id)) return species;
        return null;
    }

    /// <summary>Whether the mob's species lives in water (its pack families include <c>aquatic</c>).</summary>
    public bool IsAquatic(EntityId id) => SpeciesOf(id)?.Definition.TypeFamilies.Contains(AquaticFamily) == true;

    /// <summary>Whether the mob's species is undead (its pack families include <c>undead</c>).</summary>
    public bool IsUndead(EntityId id) => SpeciesOf(id)?.Definition.TypeFamilies.Contains(UndeadFamily) == true;

    /// <summary>
    /// Whether the sun sets the mob alight: its species has <c>minecraft:burns_in_daylight</c> (ADR §234). The husk is undead and does not
    /// burn, so this is the pack component, not the family.
    /// </summary>
    public bool BurnsInDaylight(EntityId id) => SpeciesOf(id)?.Definition.BurnsInDaylight == true;

    /// <summary>What the mob's species breathes (ADR §220), or null when it does not breathe or is not a mob.</summary>
    public BreathProfile? BreathOf(EntityId id) => SpeciesOf(id)?.Definition.Breath;

    /// <summary>
    /// Whether a new mob of <paramref name="species"/> spawned by <c>/summon</c> or the natural spawner is a baby: a draw against its
    /// pack spawn chance (ADR §233), from the registry's own random.
    /// </summary>
    public bool RollsBaby(ISpecies species) => species.Definition.Baby is { } baby && _random.NextSingle() < baby.Chance;

    private readonly Random _random = new();

    /// <summary>Whether the mob's species has a ranged attack (ADR §224).</summary>
    public bool IsRanged(EntityId id) => SpeciesOf(id)?.Definition.Ranged is not null;
}
