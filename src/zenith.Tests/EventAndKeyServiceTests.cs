using System.Security.Cryptography;
using Xunit;
using Zenith.Event;
using Zenith.Network.NetherNet;
using Zenith.Session;

namespace Zenith.Tests;

/// <summary>
/// ADR §198: events are loop facts with counted listener failures, nothing on the network thread publishes one, and one Franchise
/// key service feeds both the RakNet login and the NetherNet verifier.
/// </summary>
public class EventAndKeyServiceTests
{
    private sealed record Ping(int Value);

    [Fact]
    public void A_failing_listener_is_counted_and_the_next_one_still_runs()
    {
        var bus = new EventBus();
        var seen = new List<int>();
        bus.Subscribe<Ping>(_ => throw new InvalidOperationException("boom"));
        bus.Subscribe<Ping>(p => seen.Add(p.Value));

        bus.Publish(new Ping(1));
        bus.Publish(new Ping(2));

        Assert.Equal([1, 2], seen);
        Assert.Equal(2, bus.ListenerFailures);
    }

    [Fact]
    public void Nothing_on_the_network_thread_publishes_an_event()
    {
        var offenders = new List<string>();
        foreach (var folder in new[] { "Session/Handler", "Network" })
            foreach (var file in Directory.EnumerateFiles(RepoPaths.Source(folder), "*.cs", SearchOption.AllDirectories))
                if (File.ReadAllText(file).Contains("EventBus.Publish(", StringComparison.Ordinal))
                    offenders.Add(Path.GetFileName(file));
        Assert.Empty(offenders);
        Assert.Null(typeof(EventBus).Assembly.GetType("Zenith.Event.ProtocolNegotiateEvent"));
    }

    [Fact]
    public async Task One_key_service_downloads_once_and_feeds_the_verifier()
    {
        var downloads = 0;
        using var rsa = RSA.Create(2048);
        IReadOnlyList<RSAParameters> keySet = [rsa.ExportParameters(false)];
        using var keys = new FranchiseKeyService(_ => { downloads++; return Task.FromResult(keySet); });
        var verifier = new FranchiseTokenVerifier(keys, required: true, _ => { });

        Assert.Null(keys.Fresh());
        Assert.False(verifier.HasKeys);

        await keys.GetAsync(CancellationToken.None);
        await keys.GetAsync(CancellationToken.None);

        Assert.Equal(1, downloads);
        Assert.Same(keySet, keys.Fresh());
        Assert.True(verifier.HasKeys); // the NetherNet verifier reads the same set the login reads
    }

    [Fact]
    public void Only_the_key_service_holds_an_http_client_and_only_the_server_refreshes_it()
    {
        var root = RepoPaths.Source();
        var files = Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"))
            .ToList();
        string Rel(string f) => Path.GetRelativePath(root, f).Replace(Path.DirectorySeparatorChar, '/');

        Assert.Equal(["Session/FranchiseKeyService.cs"],
            files.Where(f => File.ReadAllText(f).Contains("new HttpClient", StringComparison.Ordinal)).Select(Rel).ToArray());
        Assert.Equal(["Server/ZenithServer.cs"],
            files.Where(f => File.ReadAllText(f).Contains(".KeepFreshAsync(", StringComparison.Ordinal)).Select(Rel).ToArray());
    }
}
