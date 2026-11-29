using System.Reflection;
using System.Text.RegularExpressions;
using Xunit;

namespace Zenith.Tests;

/// <summary>ADR §184: one runtime builder; <c>ServerContext</c> is a projection; the domain player does not depend on the session layer.</summary>
public sealed class RuntimeCompositionTests
{
    [Fact]
    public void Server_context_only_assigns_what_the_runtime_built()
    {
        var source = File.ReadAllText(Path.Combine(RepoPaths.Root, "src", "zenith", "Server", "ServerContext.cs"));
        var constructor = source[source.IndexOf("public ServerContext(", StringComparison.Ordinal)..];
        Assert.DoesNotContain("??", constructor);
        Assert.DoesNotMatch(new Regex(@"=\s*new\s"), constructor);
        Assert.DoesNotMatch(new Regex(@"\?\s+\w+\s*=\s*null"), constructor);
    }

    [Fact]
    public void The_player_has_no_member_of_a_session_layer_type()
    {
        var offenders = typeof(Zenith.Player.Player)
            .GetMembers(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
            .Select(m => (m.Name, Type: m switch
            {
                PropertyInfo p => p.PropertyType,
                FieldInfo f => f.FieldType,
                _ => null
            }))
            .Where(m => m.Type?.Namespace?.StartsWith("Zenith.Session", StringComparison.Ordinal) == true)
            .Select(m => $"{m.Name}: {m.Type}")
            .ToList();
        Assert.Empty(offenders);
    }

    [Fact]
    public void Gameplay_never_imports_the_session_layer()
    {
        var folder = Path.Combine(RepoPaths.Root, "src", "zenith", "Gameplay");
        var offenders = Directory.GetFiles(folder, "*.cs", SearchOption.AllDirectories)
            .Where(f => File.ReadLines(f).Any(l => l.Trim() == "using Zenith.Session;"))
            .Select(Path.GetFileName)
            .ToList();
        Assert.Empty(offenders);
    }

    [Fact]
    public void A_test_fixture_runs_the_servers_lifecycle_listeners()
    {
        var fx = new IntentTestFixture();
        var player = fx.AddInGamePlayer("leaving");
        Assert.True(player.Chunks.TryBegin(0, 0, out var epoch));
        fx.World.ChunkResidency.Acquire(0, 0);
        player.Chunks.RememberMany([(0, 0)]);
        _ = epoch;

        fx.Context.EventBus.Publish(new Zenith.Event.PlayerQuitEvent(player, wasInGame: true));

        Assert.Equal(0, fx.World.ChunkResidency.ViewerCount(0, 0));
    }
}
