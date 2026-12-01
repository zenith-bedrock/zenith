using System.Text.Json;
using System.Text.Json.Serialization;

namespace Zenith.Gameplay.Permissions;

/// <summary>
/// What <c>/op</c> and <c>/deop</c> changed on top of the configured operators (ADR §214): who was opped, and who was de-opped (which
/// also removes a configured operator). The names are only there for a human reading the file; identity is the uuid.
/// </summary>
sealed record OperatorOverrides(IReadOnlyDictionary<Guid, string> Opped, IReadOnlyDictionary<Guid, string> Deopped)
{
    public static readonly OperatorOverrides None = new(new Dictionary<Guid, string>(), new Dictionary<Guid, string>());

    public bool IsEmpty => Opped.Count == 0 && Deopped.Count == 0;

    /// <summary>The operators the configuration lists, plus those opped, minus those de-opped.</summary>
    public IEnumerable<Guid> Apply(IEnumerable<Guid> configured) =>
        configured.Concat(Opped.Keys).Where(id => !Deopped.ContainsKey(id)).Distinct();

    public OperatorOverrides With(Guid subject, string name, bool isOperator)
    {
        var opped = new Dictionary<Guid, string>(Opped);
        var deopped = new Dictionary<Guid, string>(Deopped);
        if (isOperator) { opped[subject] = name; deopped.Remove(subject); }
        else { deopped[subject] = name; opped.Remove(subject); }
        return new OperatorOverrides(opped, deopped);
    }
}

/// <summary>
/// The Zenith-owned file that keeps <see cref="OperatorOverrides"/> across restarts (<c>zenith-operators.json</c> in the data
/// directory). The user's <c>zenith.yml</c> is never rewritten: its operator list stays what the user wrote, and this file is the
/// runtime layer over it. Writes go to a temporary file that replaces the old one, so a crash leaves the old list or the new, never half.
/// </summary>
sealed class OperatorStore(string path)
{
    public const string FileName = "zenith-operators.json";

    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public string Path => path;

    /// <summary>The saved overrides, or none when the file does not exist. A file that cannot be read throws: guessing would de-op or op someone.</summary>
    public OperatorOverrides Load()
    {
        if (!File.Exists(path)) return OperatorOverrides.None;
        try
        {
            var file = JsonSerializer.Deserialize<FileShape>(File.ReadAllText(path), Options)
                       ?? throw new InvalidDataException("the file is empty");
            return new OperatorOverrides(ToMap(file.Opped), ToMap(file.Deopped));
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException or FormatException)
        {
            throw new InvalidOperationException($"{path} is not a valid operator list: {ex.Message}", ex);
        }
    }

    /// <summary>Saves <paramref name="overrides"/>; throws <see cref="IOException"/> or <see cref="UnauthorizedAccessException"/> when the disk refuses.</summary>
    public void Save(OperatorOverrides overrides)
    {
        var directory = System.IO.Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        var shape = new FileShape(ToList(overrides.Opped), ToList(overrides.Deopped));
        var temporary = path + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(shape, Options));
        File.Move(temporary, path, overwrite: true);
    }

    private static Dictionary<Guid, string> ToMap(List<Entry>? entries)
    {
        var map = new Dictionary<Guid, string>();
        foreach (var entry in entries ?? [])
        {
            if (!Guid.TryParse(entry.Uuid, out var id) || id == Guid.Empty)
                throw new InvalidDataException($"'{entry.Uuid}' is not an identity UUID");
            map[id] = entry.Name ?? "";
        }

        return map;
    }

    private static List<Entry> ToList(IReadOnlyDictionary<Guid, string> map) =>
        map.Select(pair => new Entry(pair.Key.ToString("D"), pair.Value)).OrderBy(entry => entry.Uuid, StringComparer.Ordinal).ToList();

    private sealed record Entry([property: JsonPropertyName("uuid")] string Uuid, [property: JsonPropertyName("name")] string? Name);

    private sealed record FileShape(
        [property: JsonPropertyName("opped")] List<Entry>? Opped,
        [property: JsonPropertyName("deopped")] List<Entry>? Deopped);
}
