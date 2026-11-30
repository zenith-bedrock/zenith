using System.Text.RegularExpressions;
using Xunit;

namespace Zenith.Tests;

/// <summary>
/// The decision log is a convention, so it is checked like code: every `ADR §N` cited in source resolves to a record, each record
/// carries its own number, and the index lists every file. Reads the repository's files (see <see cref="RepoPaths"/>).
/// </summary>
public partial class AdrRecordTests
{
    private static readonly string RepoRoot = RepoPaths.Root;

    [GeneratedRegex(@"ADR §(\d+[a-z]?)")]
    private static partial Regex Citation();

    [Fact]
    public void Every_ADR_cited_in_source_has_a_record()
    {
        // The records' prefixes are listed once, and build output is never entered: a directory listing per citation and a walk
        // through every bin/ and obj/ tree made this the slowest text check in the suite.
        var recorded = Directory.EnumerateFiles(Path.Combine(RepoRoot, "docs", "adr"), "*.md")
            .Select(path => Path.GetFileName(path)!)
            .Where(name => name.Contains('-'))
            .Select(name => name[..name.IndexOf('-')])
            .ToHashSet(StringComparer.Ordinal);
        var missing = new SortedSet<string>();
        foreach (var file in SourceFiles(Path.Combine(RepoRoot, "src")))
        {
            foreach (Match m in Citation().Matches(File.ReadAllText(file)))
            {
                if (!recorded.Contains(PrefixFor(m.Groups[1].Value)))
                    missing.Add($"§{m.Groups[1].Value} (cited in {Path.GetFileName(file)})");
            }
        }

        Assert.True(missing.Count == 0, "ADR citations with no record in docs/adr:\n" + string.Join("\n", missing));
    }

    [Fact]
    public void Every_record_names_its_own_number_and_is_listed_in_the_index()
    {
        var adrDir = Path.Combine(RepoRoot, "docs", "adr");
        var index = File.ReadAllText(Path.Combine(adrDir, "README.md"));
        var problems = new List<string>();
        var records = Directory.GetFiles(adrDir, "0*.md");
        Assert.NotEmpty(records);

        foreach (var file in records)
        {
            var name = Path.GetFileName(file);
            var number = Regex.Match(name, @"^0*(\d+[a-z]?)-").Groups[1].Value;
            var firstLine = File.ReadLines(file).First();
            if (!firstLine.StartsWith($"# ADR §{number} ", StringComparison.Ordinal))
                problems.Add($"{name}: first line is '{firstLine}', expected it to start with '# ADR §{number} '");
            if (!index.Contains($"]({name})", StringComparison.Ordinal))
                problems.Add($"{name}: not linked from docs/adr/README.md");
        }

        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    private static IEnumerable<string> SourceFiles(string dir)
    {
        foreach (var file in Directory.EnumerateFiles(dir, "*.cs"))
            yield return file;
        foreach (var sub in Directory.EnumerateDirectories(dir))
        {
            var name = Path.GetFileName(sub);
            if (name is "bin" or "obj") continue;
            foreach (var file in SourceFiles(sub))
                yield return file;
        }
    }

    private static string PrefixFor(string number)
    {
        var digits = new string(number.TakeWhile(char.IsDigit).ToArray());
        return digits.PadLeft(4, '0') + number[digits.Length..];
    }
}
