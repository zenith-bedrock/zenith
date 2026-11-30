using System.Net;
using System.Net.Sockets;
using Zenith.Gameplay.Runtime;
using Zenith.Network;
using Zenith.Player;
using Zenith.Server;
using Xunit;
using Zenith.World;

namespace Zenith.Tests;

[Collection(ExclusiveCollection.Name)]
[Trait("Category", "Integration")] // binds real sockets or runs a server; left out of the fast loop (docs/dx.md)
public sealed class ZenithServerLifecycleTests
{
    [Fact]
    public async Task Construction_failure_releases_world_storage_before_rethrowing()
    {
        var root = Path.Combine(Path.GetTempPath(), $"zenith-startup-{Guid.NewGuid():N}");
        var storagePath = Path.Combine(root, "worlds", "startup-test");
        try
        {
            using (var storage = new Zenith.World.LevelDbChunkStorage(storagePath))
                await storage.PutWorldMetadataAsync(new Zenith.World.WorldMetadata("invalid-startup-terrain", 1));

            var config = new ServerConfig
            {
                Server = new() { Port = 0 },
                World = new() { Path = root, Name = "startup-test" }
            };
            var error = Assert.Throws<InvalidOperationException>(() => new ZenithServer(config, "startup-test.yml"));
            Assert.Contains("invalid-startup-terrain", error.Message);
            Assert.False(error.Data.Contains("StartupCleanupErrors"));

            // Reopening fails if the abandoned construction still owns the LevelDB lock/files.
            using var reopened = new Zenith.World.LevelDbChunkStorage(storagePath);
            Assert.NotNull(await reopened.GetWorldMetadataAsync());
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Run_and_shutdown_calls_share_one_lifetime_and_cleanup_operation()
    {
        var server = CreateServer(port: 0);
        var listening = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        server.Transports.OfType<Zenith.Network.RakNet.RakNetTransport>().Single().Server.OnListening = _ => listening.TrySetResult();

        var run = server.RunAsync();
        Assert.Same(run, server.RunAsync());
        await listening.Task.WaitAsync(TimeSpan.FromSeconds(1));

        var shutdown = server.ShutdownAsync();
        Assert.Same(shutdown, server.ShutdownAsync());
        await shutdown;
        await run;

        // A completed server lifetime can be observed again but never starts a second transport/loop pair.
        Assert.Same(run, server.RunAsync());
    }

    [Fact]
    public async Task Shutdown_before_run_is_idempotent_and_makes_start_invalid()
    {
        var server = CreateServer(port: 0);

        var shutdown = server.ShutdownAsync();
        Assert.Same(shutdown, server.ShutdownAsync());
        await shutdown;

        await Assert.ThrowsAsync<InvalidOperationException>(() => server.RunAsync());
    }

    [Fact]
    public async Task Startup_failure_and_concurrent_shutdown_share_one_cleanup_operation()
    {
        using var occupied = new UdpClient(new IPEndPoint(IPAddress.Any, 0));
        var port = ((IPEndPoint)occupied.Client.LocalEndPoint!).Port;
        var server = CreateServer(port);

        var run = server.RunAsync();
        var firstShutdown = server.ShutdownAsync();
        Task? secondShutdown = null;
        await Task.Run(() => secondShutdown = server.ShutdownAsync());

        Assert.NotNull(secondShutdown);
        Assert.Same(firstShutdown, secondShutdown);
        await Assert.ThrowsAnyAsync<SocketException>(() => run);
        await firstShutdown;
    }

    [Fact]
    public async Task Game_loop_failure_and_external_shutdown_share_one_cleanup_operation()
    {
        var server = CreateServer(port: 0);
        var failing = new ThrowingSystem();
        server.GameLoop.Register(failing);

        var run = server.RunAsync();
        // The loop runs on its own thread; shutting down before its first tick would cancel it before it ever fails.
        await failing.Thrown.WaitAsync(TimeSpan.FromSeconds(10));
        var firstShutdown = server.ShutdownAsync();
        Task? secondShutdown = null;
        await Task.Run(() => secondShutdown = server.ShutdownAsync());

        Assert.NotNull(secondShutdown);
        Assert.Same(firstShutdown, secondShutdown);
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => run);
        Assert.Equal("expected game-loop failure", exception.Message);
        await firstShutdown;
    }

    private static ZenithServer CreateServer(int port) => new(
        new ServerConfig { Server = new() { Port = port }, Auth = new() { Accept = ["self-signed"] } },
        configPath: "lifecycle-test.yml");

    private sealed class ThrowingSystem : IGameSystem
    {
        private readonly TaskCompletionSource _thrown = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Thrown => _thrown.Task;

        public void Tick(GameClock clock, IReadOnlyList<Player.Player> online)
        {
            _thrown.TrySetResult();
            throw new InvalidOperationException("expected game-loop failure");
        }
    }
}
