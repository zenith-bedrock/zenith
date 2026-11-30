using Zenith.Logging;
using Xunit;
using Zenith.Raknet.Enumerator;
using Zenith.Server;

namespace Zenith.Tests;

[Collection(ExclusiveCollection.Name)]
public class ServerConfigLoaderTests
{
    [Fact]
    public void Validate_accepts_nethernet_transport_and_settings()
    {
        var config = new ServerConfig
        {
            Network = new()
            {
                Transport = " NetherNet ",
                NetherNet = new() { JoinUrl = "https://example.test/join", MaxMessageSize = 4096 }
            }
        };

        config = config.Validated();
        Assert.Equal("nethernet", config.Network.Transport);
        Assert.Equal(4096, config.Network.NetherNet.MaxMessageSize);
        Assert.Equal(19132, config.Network.NetherNet.IcePortRangeStart);
        Assert.Equal(19151, config.Network.NetherNet.IcePortRangeEnd);
    }

    [Fact]
    public async Task ZenithServer_keeps_nethernet_when_requested()
    {
        var config = new ServerConfig { Network = new() { Transport = "nethernet" } };
        var dataDir = Path.Combine(Path.GetTempPath(), $"zenith-nethernet-config-{Guid.NewGuid():N}");
        var previous = Environment.GetEnvironmentVariable(ServerConfigPaths.DataDirEnvironmentVariable);
        Environment.SetEnvironmentVariable(ServerConfigPaths.DataDirEnvironmentVariable, dataDir);

        try
        {
            var server = new ZenithServer(config, "unused");
            try
            {
                Assert.Equal("nethernet", server.Config.Network.Transport);
                Assert.Equal(19132, server.Config.Network.NetherNet.IcePortRangeStart);
                Assert.Equal(19151, server.Config.Network.NetherNet.IcePortRangeEnd);
            }
            finally
            {
                await server.ShutdownAsync();
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable(ServerConfigPaths.DataDirEnvironmentVariable, previous);
            if (Directory.Exists(dataDir))
                Directory.Delete(dataDir, recursive: true);
        }
    }

    [Fact]
    public void Validate_rejects_nethernet_ice_port_range_smaller_than_player_limit()
    {
        var config = new ServerConfig
        {
            Server = new() { MaxPlayers = 4 },
            Network = new()
            {
                Transport = "nethernet",
                NetherNet = new() { IcePortRangeStart = 30000, IcePortRangeEnd = 30002 }
            }
        };

        var exception = Assert.Throws<InvalidOperationException>(() => config.Validated());
        Assert.Contains("at least server.max-players ports", exception.Message);
    }

    [Fact]
    public void Validate_derives_nethernet_ice_range_from_server_port_and_capacity()
    {
        var config = new ServerConfig
        {
            Server = new() { Port = 40000, MaxPlayers = 5 },
            Network = new() { Transport = "nethernet" }
        };

        config = config.Validated();

        Assert.Equal(40000, config.Network.NetherNet.IcePortRangeStart);
        Assert.Equal(40004, config.Network.NetherNet.IcePortRangeEnd);
    }

    [Fact]
    public void Validate_rejects_unknown_transport()
    {
        var config = new ServerConfig { Network = new() { Transport = "quic" } };
        var exception = Assert.Throws<InvalidOperationException>(() => config.Validated());
        Assert.Contains("network.transport", exception.Message);
    }

    [Fact]
    public void Validate_rejects_nethernet_join_url_with_query_or_fragment()
    {
        var config = new ServerConfig
        {
            Network = new()
            {
                Transport = "nethernet",
                NetherNet = new() { JoinUrl = "https://example.test/signaling?token=secret" }
            }
        };

        var exception = Assert.Throws<InvalidOperationException>(() => config.Validated());
        Assert.Contains("without a query or fragment", exception.Message);
    }

    [Fact]
    public void LoadOrCreate_writes_defaults_then_loads()
    {
        var path = Path.Combine(Path.GetTempPath(), $"zenith-cfg-{Guid.NewGuid():N}.yml");
        try
        {
            Assert.False(File.Exists(path));
            var config = ServerConfigLoader.LoadOrCreate(path);
            Assert.True(File.Exists(path));
            Assert.Equal(19132, config.Server.Port);
            Assert.Equal(20, config.Server.MaxPlayers);
            Assert.True(config.Auth.AllowsXbox);
            Assert.True(config.Auth.AllowsSelfSigned);
            Assert.True(config.Auth.AllowsOfflineFallback);
            Assert.False(config.Auth.RequireStrictXbox);
            Assert.Equal("", config.World.Path);
            Assert.Equal("info", config.Log.Server);
            Assert.Equal("warn", config.Log.Raknet);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void LoadOrCreate_yaml_without_log_section_keeps_defaults()
    {
        var path = Path.Combine(Path.GetTempPath(), $"zenith-cfg-{Guid.NewGuid():N}.yml");
        try
        {
            File.WriteAllText(path, """
                server:
                  port: 19132
                  motd: Custom
                auth:
                  accept:
                    - xbox
                    - self-signed
                    - offline
                """);
            var config = ServerConfigLoader.LoadOrCreate(path);
            Assert.Equal("info", config.Log.Server);
            Assert.Equal("warn", config.Log.Raknet);
            Assert.Equal(
                LogLevel.Info | LogLevel.Warning | LogLevel.Error,
                ServerConfig.ParseLogLevel(config.Log.Server, "server"));
            Assert.Equal(
                LogLevel.Warning | LogLevel.Error,
                ServerConfig.ParseLogLevel(config.Log.Raknet, "raknet"));
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void LoadOrCreate_applies_log_overrides()
    {
        var path = Path.Combine(Path.GetTempPath(), $"zenith-cfg-{Guid.NewGuid():N}.yml");
        try
        {
            File.WriteAllText(path, """
                server:
                  port: 19132
                  motd: Custom
                auth:
                  accept:
                    - xbox
                log:
                  server: debug
                  raknet: error
                """);
            var config = ServerConfigLoader.LoadOrCreate(path);
            Assert.Equal("debug", config.Log.Server);
            Assert.Equal("error", config.Log.Raknet);
            Assert.Equal(LogLevel.All, ServerConfig.ParseLogLevel(config.Log.Server, "server"));
            Assert.Equal(LogLevel.Error, ServerConfig.ParseLogLevel(config.Log.Raknet, "raknet"));
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void LoadOrCreate_rejects_directory_path()
    {
        var path = Path.Combine(Path.GetTempPath(), $"zenith-cfg-dir-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        try
        {
            var ex = Assert.Throws<InvalidOperationException>(() => ServerConfigLoader.LoadOrCreate(path));
            Assert.Contains("is a directory", ex.Message);
        }
        finally
        {
            Directory.Delete(path);
        }
    }

    [Fact]
    public void LoadOrCreate_applies_overrides()
    {
        var path = Path.Combine(Path.GetTempPath(), $"zenith-cfg-{Guid.NewGuid():N}.yml");
        try
        {
            File.WriteAllText(path, """
                server:
                  port: 25565
                  motd: Custom
                  max-players: 5
                auth:
                  accept:
                    - xbox
                """);
            var config = ServerConfigLoader.LoadOrCreate(path);
            Assert.Equal(25565, config.Server.Port);
            Assert.Equal("Custom", config.Server.Motd);
            Assert.Equal(5, config.Server.MaxPlayers);
            Assert.True(config.Auth.RequireStrictXbox);
            Assert.True(config.Auth.AllowsXbox);
            Assert.False(config.Auth.AllowsSelfSigned);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void LoadOrCreate_rejects_obsolete_require_chain_signatures()
    {
        var path = Path.Combine(Path.GetTempPath(), $"zenith-cfg-{Guid.NewGuid():N}.yml");
        try
        {
            File.WriteAllText(path, """
                server:
                  port: 19132
                  motd: Test
                auth:
                  require-chain-signatures: false
                """);
            var ex = Assert.Throws<InvalidOperationException>(() => ServerConfigLoader.LoadOrCreate(path));
            Assert.Contains("require-chain-signatures was removed", ex.Message);
            Assert.Contains("auth.accept", ex.Message);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void Validate_rejects_unknown_auth_accept_mode()
    {
        var config = new ServerConfig();
        config = config with { Auth = config.Auth with { Accept = ["xbox", "guest"] } };
        var ex = Assert.Throws<InvalidOperationException>(() => config.Validated());
        Assert.Contains("unknown mode", ex.Message);
    }

    [Fact]
    public void Validate_rejects_empty_auth_accept()
    {
        var config = new ServerConfig();
        config = config with { Auth = config.Auth with { Accept = [] } };
        var ex = Assert.Throws<InvalidOperationException>(() => config.Validated());
        Assert.Contains("auth.accept", ex.Message);
    }

    [Fact]
    public void Validate_rejects_invalid_port()
    {
        var config = new ServerConfig();
        config = config with { Server = config.Server with { Port = 0 } };
        Assert.Throws<InvalidOperationException>(() => config.Validated());
    }

    [Fact]
    public void Validate_rejects_zero_rate_capacity()
    {
        var config = new ServerConfig();
        config = config with { Chat = config.Chat with { RateCapacity = 0 } };
        Assert.Throws<InvalidOperationException>(() => config.Validated());
    }

    [Fact]
    public void LoadOrCreate_rejects_unknown_key()
    {
        var path = Path.Combine(Path.GetTempPath(), $"zenith-cfg-{Guid.NewGuid():N}.yml");
        try
        {
            File.WriteAllText(path, """
                server:
                  mx-players: 10
                """);
            var ex = Assert.Throws<InvalidOperationException>(() => ServerConfigLoader.LoadOrCreate(path));
            Assert.Contains("Invalid zenith.yml", ex.Message);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void Validate_normalizes_terrain_case()
    {
        var config = new ServerConfig();
        config = config with { World = config.World with { Terrain = " Noise " } };
        config = config.Validated();
        Assert.Equal("noise", config.World.Terrain);
    }

    [Fact]
    public void Validate_rejects_unsupported_terrain()
    {
        var config = new ServerConfig();
        config = config with { World = config.World with { Terrain = "caves" } };
        var ex = Assert.Throws<InvalidOperationException>(() => config.Validated());
        Assert.Contains("flat or noise", ex.Message);
    }

    [Fact]
    public void LoadOrCreate_parses_world_terrain_and_seed()
    {
        var path = Path.Combine(Path.GetTempPath(), $"zenith-test-{Guid.NewGuid():N}.yml");
        try
        {
            File.WriteAllText(path, """
                server:
                  port: 19132
                  motd: test
                  gamemode: Survival
                world:
                  name: world
                  terrain: noise
                  seed: 4242
                auth:
                  accept: [offline]
                """);
            var config = ServerConfigLoader.LoadOrCreate(path);
            Assert.Equal("noise", config.World.Terrain);
            Assert.Equal(4242, config.World.Seed);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void Validate_rejects_spawn_ready_above_view_radius()
    {
        var config = new ServerConfig();
        config = config with { World = config.World with { SpawnChunkRadius = 4 } };
        config = config with { World = config.World with { SpawnReadyRadius = 5 } };
        var ex = Assert.Throws<InvalidOperationException>(() => config.Validated());
        Assert.Contains("spawn-ready-radius", ex.Message);
    }

    [Fact]
    public void Validate_accepts_spawn_ready_equal_to_view()
    {
        var config = new ServerConfig();
        config = config with { World = config.World with { SpawnChunkRadius = 4 } };
        config = config with { World = config.World with { SpawnReadyRadius = 4 } };
        config = config.Validated();
        Assert.Equal(4, config.World.SpawnReadyRadius);
    }

    [Fact]
    public void Validate_rejects_negative_spawn_ready_radius()
    {
        var config = new ServerConfig();
        config = config with { World = config.World with { SpawnReadyRadius = -1 } };
        var ex = Assert.Throws<InvalidOperationException>(() => config.Validated());
        Assert.Contains("spawn-ready-radius", ex.Message);
    }

    [Fact]
    public void Validate_rejects_invalid_chunk_generation_worker_count()
    {
        var config = new ServerConfig();
        config = config with { World = config.World with { ChunkGenerationWorkers = 0 } };

        var ex = Assert.Throws<InvalidOperationException>(() => config.Validated());

        Assert.Contains("chunk-generation-workers", ex.Message);
    }

    [Fact]
    public void Validate_accepts_explicit_chunk_generation_worker_count()
    {
        var config = new ServerConfig();
        config = config with { World = config.World with { ChunkGenerationWorkers = 2 } };

        config = config.Validated();
    }

    [Fact]
    public void Validate_rejects_invalid_chunk_publish_budgets()
    {
        var config = new ServerConfig();
        config = config with { World = config.World with { PreSpawnColumnsPerTick = 0 } };

        var ex = Assert.Throws<InvalidOperationException>(() => config.Validated());

        Assert.Contains("pre-spawn-columns-per-tick", ex.Message);
    }

    [Fact]
    public void Validate_accepts_explicit_chunk_publish_budgets()
    {
        var config = new ServerConfig();
        config = config with { World = config.World with { PreSpawnColumnsPerTick = 4 } };
        config = config with { World = config.World with { ChunkStreamColumnsPerTick = 4 } };

        config = config.Validated();
    }

    [Fact]
    public void Validate_rejects_non_positive_socket_buffer_size()
    {
        var config = new ServerConfig();
        config = config with { Network = config.Network with { SocketBufferBytes = 0 } };

        var ex = Assert.Throws<InvalidOperationException>(() => config.Validated());

        Assert.Contains("socket-buffer-bytes", ex.Message);
    }

    [Fact]
    public void Validate_accepts_an_explicit_smaller_socket_buffer_size()
    {
        var config = new ServerConfig();
        config = config with { Network = config.Network with { SocketBufferBytes = 4 * 1024 * 1024 } };

        config = config.Validated();
    }

    [Fact]
    public void Validate_rejects_unsupported_gamemode()
    {
        var config = new ServerConfig();
        config = config with { Server = config.Server with { Gamemode = "Adventure" } };
        var ex = Assert.Throws<InvalidOperationException>(() => config.Validated());
        Assert.Contains("Survival or Creative", ex.Message);
    }

    [Fact]
    public void Validate_accepts_Survival_and_Creative()
    {
        var survival = new ServerConfig();
        survival = survival with { Server = survival.Server with { Gamemode = "Survival" } };
        survival = survival.Validated();

        var creative = new ServerConfig();
        creative = creative with { Server = creative.Server with { Gamemode = "Creative" } };
        creative = creative.Validated();
    }

    [Fact]
    public void Empty_world_path_is_in_memory_intent()
    {
        var config = new ServerConfig();
        Assert.True(string.IsNullOrEmpty(config.World.Path));
    }

    [Fact]
    public void ResolveDataRoot_relative_uses_BaseDirectory_not_cwd()
    {
        var expected = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "."));
        Assert.Equal(expected, ZenithServer.ResolveDataRoot("."));

        var nested = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "worlds"));
        Assert.Equal(nested, ZenithServer.ResolveDataRoot("./worlds"));
        Assert.StartsWith(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
            ZenithServer.ResolveDataRoot("./worlds"), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ParseLogLevel_maps_severity_ladders()
    {
        Assert.Equal(LogLevel.None, ServerConfig.ParseLogLevel("none", "server"));
        Assert.Equal(
            LogLevel.Info | LogLevel.Warning | LogLevel.Error,
            ServerConfig.ParseLogLevel("info", "server"));
        Assert.Equal(
            LogLevel.Warning | LogLevel.Error,
            ServerConfig.ParseLogLevel("warn", "raknet"));
        Assert.Equal(
            LogLevel.Warning | LogLevel.Error,
            ServerConfig.ParseLogLevel("WARNING", "raknet"));
        Assert.Equal(LogLevel.Error, ServerConfig.ParseLogLevel("error", "server"));
        Assert.Equal(LogLevel.All, ServerConfig.ParseLogLevel("debug", "server"));
        Assert.Equal(LogLevel.All, ServerConfig.ParseLogLevel("all", "raknet"));
    }

    [Fact]
    public void Validate_rejects_unknown_log_level()
    {
        var config = new ServerConfig();
        config = config with { Log = config.Log with { Server = "verbose" } };
        var ex = Assert.Throws<InvalidOperationException>(() => config.Validated());
        Assert.Contains("log.server", ex.Message);
        Assert.Contains("unknown level", ex.Message);
    }

    [Fact]
    public void ResolveDataRoot_absolute_unchanged()
    {
        var abs = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "zenith-data-root"));
        Assert.Equal(abs, ZenithServer.ResolveDataRoot(abs));
    }

    [Fact]
    public void ResolveConfigPath_uses_base_directory_without_env()
    {
        var previous = Environment.GetEnvironmentVariable(ServerConfigPaths.DataDirEnvironmentVariable);
        try
        {
            Environment.SetEnvironmentVariable(ServerConfigPaths.DataDirEnvironmentVariable, null);
            var expected = Path.Combine(AppContext.BaseDirectory, ServerConfigLoader.DefaultFileName);
            Assert.Equal(expected, ServerConfigPaths.ResolveConfigPath());
            Assert.Null(ServerConfigPaths.ResolveDataDirectory());
        }
        finally
        {
            Environment.SetEnvironmentVariable(ServerConfigPaths.DataDirEnvironmentVariable, previous);
        }
    }

    [Fact]
    public void ResolveConfigPath_uses_zenith_data_when_set()
    {
        var dataDir = Path.Combine(Path.GetTempPath(), $"zenith-data-{Guid.NewGuid():N}");
        var previous = Environment.GetEnvironmentVariable(ServerConfigPaths.DataDirEnvironmentVariable);
        try
        {
            Environment.SetEnvironmentVariable(ServerConfigPaths.DataDirEnvironmentVariable, dataDir);
            Assert.Equal(Path.GetFullPath(dataDir), ServerConfigPaths.ResolveDataDirectory());
            Assert.Equal(
                Path.Combine(Path.GetFullPath(dataDir), ServerConfigLoader.DefaultFileName),
                ServerConfigPaths.ResolveConfigPath());
        }
        finally
        {
            Environment.SetEnvironmentVariable(ServerConfigPaths.DataDirEnvironmentVariable, previous);
        }
    }

    [Fact]
    public void ResolvePersistentRoot_uses_base_directory_without_env()
    {
        var previous = Environment.GetEnvironmentVariable(ServerConfigPaths.DataDirEnvironmentVariable);
        try
        {
            Environment.SetEnvironmentVariable(ServerConfigPaths.DataDirEnvironmentVariable, null);
            Assert.Equal(AppContext.BaseDirectory, ServerConfigPaths.ResolvePersistentRoot());
        }
        finally
        {
            Environment.SetEnvironmentVariable(ServerConfigPaths.DataDirEnvironmentVariable, previous);
        }
    }

    [Fact]
    public void ResolvePersistentRoot_uses_zenith_data_when_set()
    {
        var dataDir = Path.Combine(Path.GetTempPath(), $"zenith-root-{Guid.NewGuid():N}");
        var previous = Environment.GetEnvironmentVariable(ServerConfigPaths.DataDirEnvironmentVariable);
        try
        {
            Environment.SetEnvironmentVariable(ServerConfigPaths.DataDirEnvironmentVariable, dataDir);
            Assert.Equal(Path.GetFullPath(dataDir), ServerConfigPaths.ResolvePersistentRoot());
        }
        finally
        {
            Environment.SetEnvironmentVariable(ServerConfigPaths.DataDirEnvironmentVariable, previous);
        }
    }

    [Fact]
    public void ResolveWorldDataRoot_empty_without_zenith_data_is_null()
    {
        var previous = Environment.GetEnvironmentVariable(ServerConfigPaths.DataDirEnvironmentVariable);
        try
        {
            Environment.SetEnvironmentVariable(ServerConfigPaths.DataDirEnvironmentVariable, null);
            Assert.Null(ZenithServer.ResolveWorldDataRoot(""));
            Assert.Null(ZenithServer.ResolveWorldDataRoot(null));
            Assert.Null(ZenithServer.ResolveWorldDataRoot("   "));
        }
        finally
        {
            Environment.SetEnvironmentVariable(ServerConfigPaths.DataDirEnvironmentVariable, previous);
        }
    }

    [Fact]
    public void ResolveWorldDataRoot_empty_with_zenith_data_uses_data_dir()
    {
        var dataDir = Path.Combine(Path.GetTempPath(), $"zenith-world-root-{Guid.NewGuid():N}");
        var previous = Environment.GetEnvironmentVariable(ServerConfigPaths.DataDirEnvironmentVariable);
        try
        {
            Environment.SetEnvironmentVariable(ServerConfigPaths.DataDirEnvironmentVariable, dataDir);
            Assert.Equal(Path.GetFullPath(dataDir), ZenithServer.ResolveWorldDataRoot(""));
        }
        finally
        {
            Environment.SetEnvironmentVariable(ServerConfigPaths.DataDirEnvironmentVariable, previous);
        }
    }

    [Fact]
    public void ResolveWorldDataRoot_explicit_path_wins_over_zenith_data()
    {
        var dataDir = Path.Combine(Path.GetTempPath(), $"zenith-env-{Guid.NewGuid():N}");
        var absolutePath = Path.GetFullPath(Path.Combine(Path.GetTempPath(), $"zenith-explicit-{Guid.NewGuid():N}"));
        var previous = Environment.GetEnvironmentVariable(ServerConfigPaths.DataDirEnvironmentVariable);
        try
        {
            Environment.SetEnvironmentVariable(ServerConfigPaths.DataDirEnvironmentVariable, dataDir);
            Assert.Equal(absolutePath, ZenithServer.ResolveWorldDataRoot(absolutePath));
        }
        finally
        {
            Environment.SetEnvironmentVariable(ServerConfigPaths.DataDirEnvironmentVariable, previous);
        }
    }

    [Fact]
    public void WithEnvironment_overrides_server_port_when_set()
    {
        var previous = Environment.GetEnvironmentVariable(ServerConfigOverrides.ServerPortVariable);
        try
        {
            Environment.SetEnvironmentVariable(ServerConfigOverrides.ServerPortVariable, "25565");
            var config = new ServerConfig { Server = new() { Port = 19132 } };
            config = ServerConfigOverrides.WithEnvironment(config);
            Assert.Equal(25565, config.Server.Port);
        }
        finally
        {
            Environment.SetEnvironmentVariable(ServerConfigOverrides.ServerPortVariable, previous);
        }
    }

    [Fact]
    public void WithEnvironment_leaves_port_when_unset_or_invalid()
    {
        var previous = Environment.GetEnvironmentVariable(ServerConfigOverrides.ServerPortVariable);
        try
        {
            Environment.SetEnvironmentVariable(ServerConfigOverrides.ServerPortVariable, null);
            var config = new ServerConfig { Server = new() { Port = 19132 } };
            config = ServerConfigOverrides.WithEnvironment(config);
            Assert.Equal(19132, config.Server.Port);

            Environment.SetEnvironmentVariable(ServerConfigOverrides.ServerPortVariable, "not-a-port");
            config = ServerConfigOverrides.WithEnvironment(config);
            Assert.Equal(19132, config.Server.Port);
        }
        finally
        {
            Environment.SetEnvironmentVariable(ServerConfigOverrides.ServerPortVariable, previous);
        }
    }
}
