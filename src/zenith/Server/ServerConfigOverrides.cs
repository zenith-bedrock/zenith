namespace Zenith.Server;

/// <summary>
/// Panel-facing env overrides on top of <see cref="ServerConfigLoader.LoadOrCreate"/> (ADR §68).
/// Only documents conventions used by Pterodactyl / Wings — not a general env matrix.
/// </summary>
static class ServerConfigOverrides
{
    /// <summary>Pterodactyl default allocation port (overrides yaml when set).</summary>
    public const string ServerPortVariable = "SERVER_PORT";

    /// <summary><paramref name="config"/> with the environment's overrides applied; the config itself is immutable.</summary>
    public static ServerConfig WithEnvironment(ServerConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);

        var portRaw = Environment.GetEnvironmentVariable(ServerPortVariable);
        if (!string.IsNullOrWhiteSpace(portRaw)
            && int.TryParse(portRaw.Trim(), out var port))
        {
            return config with { Server = config.Server with { Port = port } };
        }

        return config;
    }
}
