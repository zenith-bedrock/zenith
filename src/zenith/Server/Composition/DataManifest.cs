using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;

namespace Zenith.Server.Composition;

/// <summary>
/// The embedded <c>data/manifest.json</c> (ADR §185): every data file with its sha256, the protocol it was built for when it is
/// protocol-specific, and its source. Verified at boot before any catalog is parsed, so a stale or edited file stops the server
/// with its name instead of reaching a client.
/// </summary>
sealed record DataManifest(int Protocol, IReadOnlyDictionary<string, DataManifest.Entry> Files)
{
    public const string EmbeddedLogicalName = "bedrock_data_manifest.json";

    public sealed record Entry(string Sha256, long Bytes, int? Protocol, bool Migration, string Source);

    public static DataManifest Load(Assembly assembly)
    {
        using var stream = assembly.GetManifestResourceStream(EmbeddedLogicalName)
            ?? throw new InvalidOperationException($"Embedded resource '{EmbeddedLogicalName}' is missing.");
        using var document = JsonDocument.Parse(stream);
        var root = document.RootElement;
        var files = new Dictionary<string, Entry>(StringComparer.Ordinal);
        foreach (var file in root.GetProperty("files").EnumerateObject())
        {
            var v = file.Value;
            files.Add(file.Name, new Entry(
                v.GetProperty("sha256").GetString()!,
                v.GetProperty("bytes").GetInt64(),
                v.TryGetProperty("protocol", out var p) ? p.GetInt32() : null,
                v.TryGetProperty("migration", out var m) && m.GetBoolean(),
                v.GetProperty("source").GetString()!));
        }
        return new DataManifest(root.GetProperty("protocol").GetInt32(), files);
    }

    /// <summary>
    /// Every embedded data file is listed, every listed file is embedded with the recorded hash, and every protocol-specific file was
    /// built for <paramref name="protocol"/> (migration tables excepted). Returns the problems; empty means the data can be used.
    /// </summary>
    public IReadOnlyList<string> Verify(Assembly assembly, int protocol)
    {
        var problems = new List<string>();
        if (Protocol != protocol)
            problems.Add($"manifest is for protocol {Protocol}, the server speaks {protocol}");

        var embedded = assembly.GetManifestResourceNames().Where(n => n != EmbeddedLogicalName).ToHashSet(StringComparer.Ordinal);
        foreach (var unlisted in embedded.Where(n => !Files.ContainsKey(n)).Order(StringComparer.Ordinal))
            problems.Add($"{unlisted} is embedded but has no manifest entry");

        foreach (var (name, entry) in Files)
        {
            using var resource = assembly.GetManifestResourceStream(name);
            if (resource is null)
            {
                problems.Add($"{name} is in the manifest but not embedded");
                continue;
            }
            var hash = Convert.ToHexStringLower(SHA256.HashData(resource));
            if (hash != entry.Sha256 || resource.Length != entry.Bytes)
                problems.Add($"{name} does not match its manifest hash (run `bedrock-data manifest`)");
            if (entry.Protocol is { } built && built != protocol && !entry.Migration)
                problems.Add($"{name} was built for protocol {built}, the server speaks {protocol}");
        }
        return problems;
    }
}
