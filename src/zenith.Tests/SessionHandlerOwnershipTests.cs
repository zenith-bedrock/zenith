using System.Text.RegularExpressions;
using Xunit;

namespace Zenith.Tests;

/// <summary>
/// ADR §183: in-game session handlers decode, check the shape and hand over. They never read the inventory or the world, never call the
/// inventory protocol (which reads both and owns the per-session stack ids), and never fan out to peers. Those belong to the game loop.
/// The login and resource-pack handlers build the join before the player is in the world; modelling that sequence is diagnosis S8.
/// </summary>
public sealed class SessionHandlerOwnershipTests
{
    private static readonly (string Pattern, string Why)[] Forbidden =
    [
        (@"Protocol\.Inventory\b", "the inventory protocol reads authoritative stores and writes the per-session stack ids"),
        (@"\.Inventory\.(Get|Try|Set|Clear|Cursor)", "the player's inventory is written by the game loop"),
        (@"Context\.World\b", "the world is read and written by the game loop"),
        (@"PlayerVisibility\.", "peer fan-out is ordered with arrivals and departures on the loop"),
        (@"PeerRelay\.", "peer fan-out is ordered with arrivals and departures on the loop"),
        (@"SnapshotOnline\(", "peer fan-out is ordered with arrivals and departures on the loop"),
    ];

    [Fact]
    public void In_game_handlers_only_decode_and_hand_over()
    {
        var folder = Path.Combine(RepoPaths.Root, "src", "zenith", "Session", "Handler");
        var files = Directory.GetFiles(folder, "InGame*.cs");
        Assert.NotEmpty(files);

        var problems = new List<string>();
        foreach (var file in files)
        {
            var lines = File.ReadAllLines(file);
            for (var i = 0; i < lines.Length; i++)
            {
                var code = lines[i];
                var comment = code.IndexOf("//", StringComparison.Ordinal);
                if (comment >= 0) code = code[..comment];
                foreach (var (pattern, why) in Forbidden)
                {
                    if (Regex.IsMatch(code, pattern))
                        problems.Add($"{Path.GetFileName(file)}:{i + 1}: {lines[i].Trim()}  ({why})");
                }
            }
        }

        Assert.True(problems.Count == 0, "In-game handlers must hand over to the loop (ADR §183):\n" + string.Join("\n", problems));
    }
}
