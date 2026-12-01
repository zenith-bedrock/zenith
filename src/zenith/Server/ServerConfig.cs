using Zenith.Logging;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;
using Zenith.World;

namespace Zenith.Server;

/// <summary>
/// The server's configuration as <c>zenith.yml</c> states it (ADR §197). Every section is an immutable record. <see cref="Validated"/> is
/// the one place that normalizes and validates; it returns a new config with <see cref="IsValidated"/> set and never changes this one.
/// </summary>
sealed record ServerConfig
{
    public ServerSection Server { get; init; } = new();
    public WorldSection World { get; init; } = new();
    public AuthSection Auth { get; init; } = new();
    public PermissionsSection Permissions { get; init; } = new();
    public ChatSection Chat { get; init; } = new();
    public NetworkSection Network { get; init; } = new();
    public MovementSection Movement { get; init; } = new();
    public LogSection Log { get; init; } = new();

    /// <summary>Set only on the config <see cref="Validated"/> returns.</summary>
    [YamlIgnore]
    public bool IsValidated { get; private init; }

    public sealed record ServerSection
    {
        public int Port { get; init; } = 19132;
        public string Motd { get; init; } = "Zenith Bedrock";
        public string SubMotd { get; init; } = "Test";
        public int MaxPlayers { get; init; } = 20;
        public int MaxPlayersPerIp { get; init; } = 3;
        public string Gamemode { get; init; } = "Survival";
    }

    public sealed record WorldSection
    {
        /// <summary>World folder name under <c>{Path}/worlds/{Name}/</c> (default <c>world</c>).</summary>
        public string Name { get; init; } = "world";

        /// <summary>
        /// Server data root. Empty = InMemory (volatile). Non-empty ⇒ LevelDB at
        /// <c>{Path}/worlds/{Name}/</c> (ADR §20). Relative paths resolve against
        /// <see cref="AppContext.BaseDirectory"/> (next to the DLL), not the process cwd.
        /// Use <c>.</c> for persistence beside the binary; Docker sample uses <c>/app</c>.
        /// Do not set this to <c>./worlds</c> — that folder is created under the root.
        /// </summary>
        public string Path { get; init; } = "";

        public int SpawnChunkRadius { get; init; } = 4;

        /// <summary>
        /// Columns published before <c>PLAYER_SPAWN</c> (ADR §70 ready-disk).
        /// Must be <c>0..SpawnChunkRadius</c>; default 2. View radius stays on the tracker for ChunkStream.
        /// </summary>
        public int SpawnReadyRadius { get; init; } = 2;

        /// <summary>Base terrain generator: <c>flat</c> (default) or <c>noise</c> (ADR §63).</summary>
        public string Terrain { get; init; } = "flat";

        /// <summary>Seed for <c>noise</c> terrain; ignored for flat. An int64, as BDS's level seed (ADR §300).</summary>
        public long Seed { get; init; } = 1;

        /// <summary>
        /// Maximum concurrent CPU-bound base-column generations. The broker (not the thread pool)
        /// is the concurrency boundary — this is a fixed, explicit worker count, never an automatic
        /// <c>ProcessorCount</c> scale-up. Default of 4 balances a single-worker join path (scale
        /// harness: radius 2 at ~2.25s with one worker vs. ~0.84s with four) against still being a
        /// small, bounded pool; raise further only after measuring tick headroom (ADR §111).
        /// </summary>
        public int ChunkGenerationWorkers { get; init; } = 4;


        /// <summary>
        /// Maximum LevelChunk columns queued for a player before PLAYER_SPAWN in one gameplay tick.
        /// The code keeps a hard safety ceiling; this value tunes latency versus burst size.
        /// </summary>
        public int PreSpawnColumnsPerTick { get; init; } = 8;

        /// <summary>Maximum completed post-spawn columns published for one player per tick.</summary>
        public int ChunkStreamColumnsPerTick { get; init; } = 4;

        /// <summary>
        /// Ticks between resident-chunk-state eviction sweeps (ADR §114) — how often chunks with no
        /// current viewer get their overlays/chests dropped from RAM. Default 1200 (60s at 20 TPS);
        /// no grace period beyond the sweep interval itself — evict-then-rehydrate on a boundary
        /// oscillation is cheap since the underlying data was never dropped from ZLDB.
        /// </summary>
        public int ChunkResidencySweepIntervalTicks { get; init; } = 1200;
    }

    /// <summary>
    /// Login accept modes (<c>auth.accept</c>). Names: xbox | self-signed | offline.
    /// </summary>
    public sealed record AuthSection
    {
        public const string ModeXbox = "xbox";
        public const string ModeSelfSigned = "self-signed";
        public const string ModeOffline = "offline";

        public static readonly string[] AllowedModes = [ModeXbox, ModeSelfSigned, ModeOffline];

        /// <summary>Default LAN: all three modes.</summary>
        public List<string> Accept { get; init; } = [ModeXbox, ModeSelfSigned, ModeOffline];

        // The modes come from Accept itself, not from a side effect of validation: an unvalidated config answers the same way.
        private HashSet<string> Modes => (Accept ?? [])
            .Where(mode => !string.IsNullOrWhiteSpace(mode))
            .Select(mode => mode.Trim().ToLowerInvariant())
            .ToHashSet(StringComparer.Ordinal);

        [YamlIgnore]
        public bool AllowsXbox => Modes.Contains(ModeXbox);

        [YamlIgnore]
        public bool AllowsSelfSigned => Modes.Contains(ModeSelfSigned);

        [YamlIgnore]
        public bool AllowsOfflineFallback => Modes.Contains(ModeOffline);

        /// <summary>True when accept is exactly xbox; FULL login requires issuer and client key proof.</summary>
        [YamlIgnore]
        public bool RequireStrictXbox => Modes is { Count: 1 } modes && modes.Contains(ModeXbox);

        [YamlIgnore]
        public string EffectiveAcceptSummary =>
            Modes is { Count: 0 } ? "(none)" : string.Join(", ", AllowedModes.Where(Modes.Contains));

        /// <summary>The accept list checked and in canonical order and spelling.</summary>
        internal AuthSection Normalized()
        {
            if (Accept is null || Accept.Count == 0)
            {
                throw new InvalidOperationException(
                    "auth.accept must list one or more of: xbox, self-signed, offline.");
            }

            var modes = new HashSet<string>(StringComparer.Ordinal);
            foreach (var raw in Accept)
            {
                if (string.IsNullOrWhiteSpace(raw))
                {
                    throw new InvalidOperationException(
                        "auth.accept entries must not be empty. Allowed: xbox, self-signed, offline.");
                }

                var mode = raw.Trim().ToLowerInvariant();
                if (mode is not (ModeXbox or ModeSelfSigned or ModeOffline))
                {
                    throw new InvalidOperationException(
                        $"auth.accept contains unknown mode '{raw}'. Allowed: xbox, self-signed, offline.");
                }

                modes.Add(mode);
            }

            return this with { Accept = AllowedModes.Where(modes.Contains).ToList() };
        }
    }

    /// <summary>
    /// Who may do what. Operators and grants are canonical identity UUIDs (the server logs a player's UUID and trust at login).
    /// Privilege applies only to identities the server can vouch for: an Xbox login it verified, or, when
    /// <see cref="TrustSelfAsserted"/> is set, a self-signed/offline one (development only).
    /// </summary>
    public sealed record PermissionsSection
    {
        public List<string> Operators { get; init; } = [];
        public Dictionary<string, List<string>> Grants { get; init; } = [];
        public Dictionary<string, List<string>> Denies { get; init; } = [];
        public bool TrustSelfAsserted { get; init; }
    }

    public sealed record ChatSection
    {
        public int MaxLength { get; init; } = 512;
        public int RateCapacity { get; init; } = 8;
        public double RateRefillPerSecond { get; init; } = 4;
    }

    public sealed record NetworkSection
    {
        /// <summary><c>raknet</c>, <c>nethernet</c> or <c>both</c> (every listed transport accepts players at the same time).</summary>
        public string Transport { get; init; } = "raknet";
        [YamlIgnore]
        public bool UsesRakNet => Transport is "raknet" or "both";
        [YamlIgnore]
        public bool UsesNetherNet => Transport is "nethernet" or "both";
        public NetherNetSection NetherNet { get; init; } = new();
        public int CompressionThreshold { get; init; } = 256;

        /// <summary>
        /// Requested OS UDP receive/send socket buffer size, in bytes (cross-reference audit
        /// finding — previously a hardcoded <c>int.MaxValue</c> with no documented reasoning or way
        /// to tune it without a code change). Default preserves that prior behavior (request the
        /// max, the OS clamps to its actual ceiling regardless); pick a specific smaller value only
        /// after measuring packet loss under burst for your deployment, not by guessing.
        /// </summary>
        public int SocketBufferBytes { get; init; } = int.MaxValue;
    }

    public sealed record NetherNetSection
    {
        /// <summary>Public address players use to reach the signaling endpoint; its host also names the server identity.</summary>
        public string JoinUrl { get; init; } = "http://127.0.0.1:19132";

        /// <summary>Where signaling listens (<c>http://+:port</c> binds every interface). Empty derives it from <c>server.port</c>.</summary>
        public string ListenUrl { get; init; } = "";

        /// <summary>PEM certificate that turns the signaling endpoint into HTTPS; empty serves plain HTTP.</summary>
        public string TlsCertificate { get; init; } = "";
        public string TlsPrivateKey { get; init; } = "";

        /// <summary>Header carrying the real client address behind a reverse proxy (e.g. <c>X-Forwarded-For</c>); empty trusts nothing.</summary>
        public string ReverseProxyHeader { get; init; } = "";

        /// <summary>Networks (IP or CIDR) of the proxies allowed to set <see cref="ReverseProxyHeader"/>.</summary>
        public List<string> ReverseProxyNetworks { get; init; } = [];

        /// <summary>Answers Bedrock LAN discovery (UDP 7551) so the server shows up in the Friends/LAN tab.</summary>
        public bool LanDiscovery { get; init; }

        public string IceBindAddress { get; init; } = "";
        public List<string> IceServers { get; init; } = [];

        /// <summary>Serve every WebRTC connection from one UDP port (the first of the ICE range) instead of one port per player.</summary>
        public bool IceUdpMux { get; init; }
        public int IcePortRangeStart { get; init; }
        public int IcePortRangeEnd { get; init; }

        /// <summary>Public IPs offered to clients as ICE candidates (for servers behind NAT or in containers).</summary>
        public List<string> AdvertiseAddresses { get; init; } = [];

        public int Mtu { get; init; } = 1200;

        /// <summary>Largest NetherNet message one SCTP datagram sequence may carry.</summary>
        public int MaxMessageSize { get; init; } = 262144;
    }

    /// <summary>
    /// Opt-in server-side horizontal movement speed allowance (plan 005 phase I).
    /// Off by default; logs early strikes before snapping the client back.
    /// </summary>
    public sealed record MovementSection
    {
        public bool EnforceAllowance { get; init; } = false;
        public int StrikesBeforeCorrection { get; init; } = 3;
        public float ToleranceMultiplier { get; init; } = 1.35f;
    }

    /// <summary>
    /// Independent severity for Bedrock/server vs RakNet transport.
    /// Aliases are severity ladders mapped onto <see cref="LogLevel"/> flags
    /// (<c>info</c> = Info|Warning|Error, not Info alone).
    /// </summary>
    public sealed record LogSection
    {
        public string Server { get; init; } = "info";
        public string Raknet { get; init; } = "warn";

        /// <summary>
        /// When true, also writes every log line to <c>{data-root}/logs/zenith-{timestamp}.log</c>
        /// (one file per server run) and periodic diagnostics snapshots to a paired
        /// <c>zenith-diagnostics-{timestamp}.jsonl</c> — off by default so normal runs don't
        /// accumulate files.
        /// </summary>
        public bool ToFile { get; init; } = false;
    }

    /// <summary>The NetherNet section normalized (trimmed lists, derived listen URL and ICE range) and checked.</summary>
    private NetherNetSection NormalizedNetherNet()
    {
        var nn = Network.NetherNet;
        if (!Uri.TryCreate(nn.JoinUrl, UriKind.Absolute, out var joinUri) ||
            joinUri.Scheme is not ("http" or "https") ||
            !string.IsNullOrEmpty(joinUri.Query) ||
            !string.IsNullOrEmpty(joinUri.Fragment))
            throw new InvalidOperationException("network.nether-net.join-url must be an absolute http or https URL without a query or fragment.");
        var listenUrl = (string.IsNullOrWhiteSpace(nn.ListenUrl) ? $"http://+:{Server.Port}" : nn.ListenUrl).Trim();
        const string wildcardListenPrefix = "http://+:";
        var isWildcardListen = listenUrl.StartsWith(wildcardListenPrefix, StringComparison.OrdinalIgnoreCase);
        var parseableListenUrl = isWildcardListen
            ? "http://127.0.0.1:" + listenUrl[wildcardListenPrefix.Length..]
            : listenUrl;
        if (!Uri.TryCreate(parseableListenUrl, UriKind.Absolute, out var listenUri) ||
            listenUri.Scheme is not ("http" or "https") || !string.IsNullOrEmpty(listenUri.Query) ||
            !string.IsNullOrEmpty(listenUri.Fragment) || !string.IsNullOrEmpty(listenUri.UserInfo))
            throw new InvalidOperationException("network.nether-net.listen-url must be an absolute http(s) URL without a query or fragment.");

        var tlsCertificate = (nn.TlsCertificate ?? string.Empty).Trim();
        var tlsPrivateKey = (nn.TlsPrivateKey ?? string.Empty).Trim();
        if (tlsPrivateKey.Length > 0 && tlsCertificate.Length == 0)
            throw new InvalidOperationException("network.nether-net.tls-private-key requires tls-certificate.");

        var reverseProxyHeader = (nn.ReverseProxyHeader ?? string.Empty).Trim();
        var reverseProxyNetworks = nn.ReverseProxyNetworks ?? [];
        if (reverseProxyHeader.Length > 0 && reverseProxyNetworks.Count == 0)
            throw new InvalidOperationException("network.nether-net.reverse-proxy-header requires reverse-proxy-networks.");
        if (reverseProxyHeader.Length == 0 && reverseProxyNetworks.Count > 0)
            throw new InvalidOperationException("network.nether-net.reverse-proxy-networks requires reverse-proxy-header.");

        if (nn.MaxMessageSize is < 2 or > 262144)
            throw new InvalidOperationException($"network.nether-net.max-message-size must be 2..262144 (got {nn.MaxMessageSize}).");
        if (nn.Mtu is < 620 or > 4144)
            throw new InvalidOperationException($"network.nether-net.mtu must be 620..4144 (got {nn.Mtu}).");

        if (nn.IceServers is null)
            throw new InvalidOperationException("network.nether-net.ice-servers must not be null.");
        var iceServers = nn.IceServers.Select(server => server?.Trim() ?? string.Empty).ToList();
        foreach (var server in iceServers)
        {
            Zenith.NetherNet.Axolotl.Transport.WebRtc.IceServer parsed;
            try
            {
                parsed = Zenith.NetherNet.Axolotl.Transport.WebRtc.IceServer.Parse(server);
            }
            catch (ArgumentException e)
            {
                throw new InvalidOperationException($"network.nether-net.ice-servers: {e.Message}");
            }
            if (nn.IceUdpMux && parsed.IsTurn)
                throw new InvalidOperationException("network.nether-net.ice-udp-mux cannot be combined with TURN servers.");
        }
        var advertiseAddresses = (nn.AdvertiseAddresses ?? []).Select(address => address?.Trim() ?? string.Empty).ToList();
        foreach (var address in advertiseAddresses)
            if (!System.Net.IPAddress.TryParse(address, out _))
                throw new InvalidOperationException($"network.nether-net.advertise-addresses: '{address}' is not an IP address.");

        var icePortRangeStart = nn.IcePortRangeStart;
        var icePortRangeEnd = nn.IcePortRangeEnd;
        if ((icePortRangeStart == 0) != (icePortRangeEnd == 0))
            throw new InvalidOperationException("network.nether-net.ice-port-range-start and ice-port-range-end must both be 0 or both be configured.");
        if (icePortRangeStart == 0)
        {
            // Default: one UDP port per player. When RakNet shares the host it already owns server.port, so start after it.
            if (Server.Port == 0)
                throw new InvalidOperationException("server.port must be non-zero when deriving the NetherNet ICE UDP port range.");
            var start = Network.UsesRakNet ? Server.Port + 1 : Server.Port;
            var end = (long)start + Server.MaxPlayers - 1;
            if (end > 65535)
                throw new InvalidOperationException(
                    "The default NetherNet ICE port range exceeds 65535. Configure network.nether-net.ice-port-range-start and ice-port-range-end explicitly.");
            icePortRangeStart = start;
            icePortRangeEnd = (int)end;
        }
        if (icePortRangeStart is < 1 or > 65535 || icePortRangeEnd is < 1 or > 65535 ||
            icePortRangeEnd < icePortRangeStart)
            throw new InvalidOperationException("network.nether-net.ice-port-range must be 1..65535 with end >= start, or both 0 for automatic configuration.");
        if (!nn.IceUdpMux && icePortRangeEnd - icePortRangeStart + 1 < Server.MaxPlayers)
            throw new InvalidOperationException("The NetherNet ICE UDP port range must contain at least server.max-players ports (or enable ice-udp-mux).");
        if (Network.UsesRakNet && Server.Port >= icePortRangeStart && Server.Port <= icePortRangeEnd)
            throw new InvalidOperationException("The NetherNet ICE UDP port range must not include server.port when RakNet is enabled.");
    
        return nn with
        {
            ListenUrl = listenUrl,
            TlsCertificate = tlsCertificate,
            TlsPrivateKey = tlsPrivateKey,
            ReverseProxyHeader = reverseProxyHeader,
            ReverseProxyNetworks = reverseProxyNetworks,
            IceServers = iceServers,
            AdvertiseAddresses = advertiseAddresses,
            IcePortRangeStart = icePortRangeStart,
            IcePortRangeEnd = icePortRangeEnd,
        };
    }

    /// <summary>
    /// Maps yaml aliases to flag masks. <c>info</c> keeps Warning/Error;
    /// <c>debug</c>/<c>all</c> → <see cref="LogLevel.All"/>.
    /// </summary>
    internal static LogLevel ParseLogLevel(string raw, string key)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            throw new InvalidOperationException(
                $"log.{key} must not be empty. Allowed: none, info, warn, warning, error, debug, all.");
        }

        var level = raw.Trim().ToLowerInvariant();
        return level switch
        {
            "none" => LogLevel.None,
            "info" => LogLevel.Info | LogLevel.Warning | LogLevel.Error,
            "warn" or "warning" => LogLevel.Warning | LogLevel.Error,
            "error" => LogLevel.Error,
            "debug" or "all" => LogLevel.All,
            _ => throw new InvalidOperationException(
                $"log.{key} contains unknown level '{raw}'. Allowed: none, info, warn, warning, error, debug, all.")
        };
    }

    /// <summary>This config normalized and validated, with <see cref="IsValidated"/> set (ADR §197). Throws on the first invalid value.</summary>
    public ServerConfig Validated() => ValidatedCore(allowEphemeralServerPort: false);

    /// <summary>As <see cref="Validated"/>, but a RakNet-only server may ask for an ephemeral port (tests, embedded hosts).</summary>
    internal ServerConfig ValidatedForRuntime() => ValidatedCore(allowEphemeralServerPort:
        string.Equals(Network?.Transport?.Trim(), "raknet", StringComparison.OrdinalIgnoreCase));

    private ServerConfig ValidatedCore(bool allowEphemeralServerPort)
    {
        var config = this;
        var minimumPort = allowEphemeralServerPort ? 0 : 1;
        if (Server.Port < minimumPort || Server.Port > 65535)
            throw new InvalidOperationException($"server.port must be {minimumPort}..65535 (got {Server.Port}).");
        if (Server.MaxPlayers < 1)
            throw new InvalidOperationException($"server.max-players must be >= 1 (got {Server.MaxPlayers}).");
        if (Server.MaxPlayersPerIp < 1)
            throw new InvalidOperationException($"server.max-players-per-ip must be >= 1 (got {Server.MaxPlayersPerIp}).");
        if (string.IsNullOrWhiteSpace(Server.Motd))
            throw new InvalidOperationException("server.motd must not be empty.");
        if (string.IsNullOrWhiteSpace(Server.Gamemode))
            throw new InvalidOperationException("server.gamemode must not be empty.");
        if (Server.Gamemode is not ("Survival" or "Creative"))
            throw new InvalidOperationException(
                $"server.gamemode must be Survival or Creative (got '{Server.Gamemode}').");

        if (World.SpawnChunkRadius is < 0 or > 32)
            throw new InvalidOperationException($"world.spawn-chunk-radius must be 0..32 (got {World.SpawnChunkRadius}).");
        if (World.SpawnReadyRadius is < 0 or > 32)
            throw new InvalidOperationException($"world.spawn-ready-radius must be 0..32 (got {World.SpawnReadyRadius}).");
        if (World.SpawnReadyRadius > World.SpawnChunkRadius)
            throw new InvalidOperationException(
                $"world.spawn-ready-radius must be 0..spawn-chunk-radius " +
                $"(got ready={World.SpawnReadyRadius}, view={World.SpawnChunkRadius}).");
        if (World.ChunkGenerationWorkers is < 1 or > 64)
            throw new InvalidOperationException(
                $"world.chunk-generation-workers must be 1..64 (got {World.ChunkGenerationWorkers}).");
        if (World.PreSpawnColumnsPerTick is < 1 or > 64)
            throw new InvalidOperationException(
                $"world.pre-spawn-columns-per-tick must be 1..64 (got {World.PreSpawnColumnsPerTick}).");
        if (World.ChunkStreamColumnsPerTick is < 1 or > 32)
            throw new InvalidOperationException(
                $"world.chunk-stream-columns-per-tick must be 1..32 (got {World.ChunkStreamColumnsPerTick}).");
        if (World.ChunkResidencySweepIntervalTicks < 20)
            throw new InvalidOperationException(
                $"world.chunk-residency-sweep-interval-ticks must be >= 20 (got {World.ChunkResidencySweepIntervalTicks}).");
        if (string.IsNullOrWhiteSpace(World.Name))
            throw new InvalidOperationException("world.name must not be empty.");
        config = config with { World = World with { Terrain = TerrainProviders.NormalizeMode(World.Terrain) } };
        if (config.World.Terrain is not ("flat" or "noise"))
            throw new InvalidOperationException(
                $"world.terrain must be flat or noise (got '{config.World.Terrain}').");

        config = config with { Auth = Auth.Normalized() };

        if (Chat.MaxLength < 1)
            throw new InvalidOperationException($"chat.max-length must be >= 1 (got {Chat.MaxLength}).");
        if (Chat.RateCapacity <= 0)
            throw new InvalidOperationException($"chat.rate-capacity must be > 0 (got {Chat.RateCapacity}).");
        if (Chat.RateRefillPerSecond <= 0)
            throw new InvalidOperationException($"chat.rate-refill-per-second must be > 0 (got {Chat.RateRefillPerSecond}).");

        if (Network is null || Network.NetherNet is null)
            throw new InvalidOperationException("network and network.nether-net must not be null.");
        config = config with { Network = Network with { Transport = (Network.Transport ?? string.Empty).Trim().ToLowerInvariant() } };
        if (config.Network.Transport is not ("raknet" or "nethernet" or "both"))
            throw new InvalidOperationException($"network.transport must be raknet, nethernet or both (got '{config.Network.Transport}').");
        if (config.Network.UsesNetherNet)
            config = config with { Network = config.Network with { NetherNet = config.NormalizedNetherNet() } };

        if (Network.CompressionThreshold < 0)
            throw new InvalidOperationException($"network.compression-threshold must be >= 0 (got {Network.CompressionThreshold}).");
        if (Network.SocketBufferBytes <= 0)
            throw new InvalidOperationException($"network.socket-buffer-bytes must be > 0 (got {Network.SocketBufferBytes}).");

        var movement = Movement ?? new MovementSection();
        if (movement.StrikesBeforeCorrection is < 1 or > 20)
            throw new InvalidOperationException(
                $"movement.strikes-before-correction must be 1..20 (got {movement.StrikesBeforeCorrection}).");
        if (!float.IsFinite(movement.ToleranceMultiplier) || movement.ToleranceMultiplier < 1f || movement.ToleranceMultiplier > 5f)
            throw new InvalidOperationException(
                $"movement.tolerance-multiplier must be 1..5 (got {movement.ToleranceMultiplier}).");

        var log = Log ?? new LogSection();
        _ = ParseLogLevel(log.Server, "server");
        _ = ParseLogLevel(log.Raknet, "raknet");

        return config with { Movement = movement, Log = log, IsValidated = true };
    }
}

/// <summary>Reads (or creates) <c>zenith.yml</c>; <see cref="Load"/> also applies the environment and validates once (ADR §197).</summary>
static class ServerConfigLoader
{
    public const string DefaultFileName = "zenith.yml";

    private const string ObsoleteAuthKeyMessage =
        "auth.require-chain-signatures was removed. " +
        "Use auth.accept: [xbox], [xbox, self-signed], or [xbox, self-signed, offline]. " +
        "See deploy/zenith.yml.";

    private static readonly IDeserializer Deserializer = new DeserializerBuilder()
        .WithNamingConvention(HyphenatedNamingConvention.Instance)
        .Build();

    private static readonly ISerializer Serializer = new SerializerBuilder()
        .WithNamingConvention(HyphenatedNamingConvention.Instance)
        .ConfigureDefaultValuesHandling(DefaultValuesHandling.OmitNull)
        .Build();

    /// <summary>
    /// Carrega config do path. Se o arquivo não existir, grava defaults.
    /// Falha de I/O na escrita ou chave desconhecida / bounds inválidos = exception (abort boot).
    /// </summary>
    public static ServerConfig LoadOrCreate(string path)
    {
        // Docker bind-mount of a missing host *file* creates a directory; File.Exists is false then.
        if (Directory.Exists(path))
        {
            throw new InvalidOperationException(
                $"Config path '{path}' is a directory. " +
                "If you mounted a config file, ensure the host file exists before deploy. " +
                "Docker creates a directory when the source file is missing. " +
                "Prefer a single volume on /data with ZENITH_DATA (see deploy/README.md). " +
                "Remove any bogus directory at that mount path and redeploy.");
        }

        if (!File.Exists(path))
        {
            var defaults = new ServerConfig();
            _ = defaults.Validated(); // the shipped defaults must be valid before they are written
            try
            {
                var yaml = Serializer.Serialize(defaults);
                File.WriteAllText(path, yaml);
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException(
                    $"Failed to write default config to '{path}'. Zenith will not start without a writable config file.",
                    ex);
            }
        }

        string text;
        try
        {
            text = File.ReadAllText(path);
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException($"Failed to read config '{path}'.", ex);
        }

        RejectObsoleteAuthKeys(text, path);

        ServerConfig config;
        try
        {
            // Sem IgnoreUnmatchedProperties: typo de chave (ex. mx-players) falha no deserialize.
            config = Deserializer.Deserialize<ServerConfig>(text)
                     ?? throw new InvalidOperationException($"Config '{path}' deserialized to null.");
        }
        catch (YamlDotNet.Core.YamlException ex)
        {
            var msg = ex.Message;
            if (msg.Contains("require-chain-signatures", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    $"Invalid zenith.yml ({path}): {ObsoleteAuthKeyMessage}",
                    ex);
            }

            throw new InvalidOperationException(
                $"Invalid zenith.yml ({path}): {ex.Message}",
                ex);
        }

        return config;
    }

    /// <summary>The config the server runs with: the file (created with defaults if missing), the environment overrides, validated once.</summary>
    public static ServerConfig Load(string path) =>
        ServerConfigOverrides.WithEnvironment(LoadOrCreate(path)).Validated();

    private static void RejectObsoleteAuthKeys(string yamlText, string path)
    {
        // Loud abort — do not migrate or rewrite the operator's file.
        foreach (var line in yamlText.Split('\n'))
        {
            var trimmed = line.TrimStart();
            if (trimmed.StartsWith('#')) continue;
            if (trimmed.StartsWith("require-chain-signatures:", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    $"Invalid zenith.yml ({path}): {ObsoleteAuthKeyMessage}");
            }
        }
    }
}
