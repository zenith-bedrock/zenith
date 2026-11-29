using System.Reflection;
using System.Text.Json;

namespace Zenith.World;

/// <summary>What the rules need to know about a biome: its BDS id, its tags, and its climate (<c>minecraft:tags</c> and <c>minecraft:climate</c> of the pack).</summary>
sealed record BiomeInfo(OverworldBiomeKind Kind, string Id, IReadOnlySet<string> Tags, float Temperature, float Downfall, float SnowAccumulationMin, float SnowAccumulationMax);

/// <summary>The biomes Zenith generates, with the pack's tags and climate, from the embedded <c>data/biome_tags.json</c>. Every kind the generator can produce must be listed; a missing one fails at load.</summary>
sealed class BiomeCatalog
{
    public const string ResourceName = "biome_tags.json";

    /// <summary>The BDS BiomeDefinitionList data (ADR §185): every vanilla biome with its tags.</summary>
    public const string VanillaBiomesResourceName = "join/biome_definitions.json";

    private static readonly Lazy<BiomeCatalog> Loaded = new(() =>
    {
        var assembly = Assembly.GetExecutingAssembly();
        using var stream = assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"Embedded resource '{ResourceName}' not found.");
        using var vanilla = assembly.GetManifestResourceStream(VanillaBiomesResourceName)
            ?? throw new InvalidOperationException($"Embedded resource '{VanillaBiomesResourceName}' not found.");
        return Parse(stream, VanillaTags(vanilla));
    });

    public static BiomeCatalog Default => Loaded.Value;

    private readonly Dictionary<OverworldBiomeKind, BiomeInfo> _byKind;

    private readonly IReadOnlySet<string> _knownTags;

    private BiomeCatalog(Dictionary<OverworldBiomeKind, BiomeInfo> byKind, IReadOnlySet<string> knownTags)
    {
        _byKind = byKind;
        _knownTags = knownTags;
    }

    public BiomeInfo Of(OverworldBiomeKind kind) => _byKind[kind];

    /// <summary>
    /// Whether some vanilla biome carries this tag (a filter naming any other tag is a typo). A pack filter may name a tag none of Zenith's
    /// biomes has (spawn rules exclude <c>sulfur_caves</c>); it is still a real tag.
    /// </summary>
    public bool HasTag(string tag) => _knownTags.Contains(tag) || _byKind.Values.Any(b => b.Tags.Contains(tag));

    public bool HasBiome(string id) => _byKind.Values.Any(b => b.Id == id);

    /// <summary>The tags of every biome in the BiomeDefinitionList data (tags are indices into its string list).</summary>
    public static IReadOnlySet<string> VanillaTags(Stream biomeDefinitions)
    {
        using var doc = JsonDocument.Parse(biomeDefinitions);
        var strings = doc.RootElement.GetProperty("strings").EnumerateArray().Select(s => s.GetString()!).ToArray();
        var tags = new HashSet<string>(StringComparer.Ordinal);
        foreach (var biome in doc.RootElement.GetProperty("biomes").EnumerateArray())
            if (biome.TryGetProperty("tags", out var indices) && indices.ValueKind == JsonValueKind.Array)
                foreach (var index in indices.EnumerateArray()) tags.Add(strings[index.GetInt32()]);
        return tags;
    }

    public static BiomeCatalog Parse(Stream json, IReadOnlySet<string>? knownTags = null)
    {
        using var doc = JsonDocument.Parse(json);
        var byKind = new Dictionary<OverworldBiomeKind, BiomeInfo>();
        foreach (var b in doc.RootElement.GetProperty("biomes").EnumerateArray())
        {
            var kindText = b.GetProperty("kind").GetString();
            if (!Enum.TryParse<OverworldBiomeKind>(kindText, ignoreCase: true, out var kind)) throw Invalid($"unknown biome kind '{kindText}'");
            if (byKind.ContainsKey(kind)) throw Invalid($"biome '{kindText}' is listed twice");
            var tags = b.GetProperty("tags").EnumerateArray().Select(t => t.GetString()!).ToHashSet(StringComparer.Ordinal);
            var snow = b.GetProperty("snowAccumulation");
            byKind[kind] = new BiomeInfo(kind, b.GetProperty("id").GetString()!, tags,
                b.GetProperty("temperature").GetSingle(), b.GetProperty("downfall").GetSingle(), snow[0].GetSingle(), snow[1].GetSingle());
        }

        foreach (var kind in Enum.GetValues<OverworldBiomeKind>())
            if (!byKind.ContainsKey(kind)) throw Invalid($"biome kind '{kind}' has no entry");
        return new BiomeCatalog(byKind, knownTags ?? new HashSet<string>(StringComparer.Ordinal));
    }

    private static InvalidDataException Invalid(string message) => new($"{ResourceName}: {message}.");
}
