using Zenith.Gameplay.Runtime;
using Zenith.Diagnostics;
using Zenith.Network;
using Zenith.World;

namespace Zenith.Server;

/// <summary>
/// Zenith's fixed diagnostics layout. This adapter owns names and sampled server facts while the
/// leaf library remains domain-free; no gameplay state is retained or mutated here.
/// </summary>
sealed class ServerRuntimeDiagnostics : IDisposable
{
    private readonly CounterMetric _overBudgetTicks;
    private readonly CounterMetric _packetsSent;
    private readonly CounterMetric _packetsReceived;
    private readonly CounterMetric _packetBytesSent;
    private readonly CounterMetric _packetBytesReceived;
    private readonly GaugeMetric _tps;
    private readonly GaugeMetric _players;
    private readonly GaugeMetric _actors;
    private readonly GaugeMetric _chunks;
    private readonly GaugeMetric _systems;
    private readonly GaugeMetric _allocations;
    private readonly GaugeMetric _managedBytes;
    private readonly GaugeMetric _gen0;
    private readonly GaugeMetric _gen1;
    private readonly GaugeMetric _gen2;
    private readonly GaugeMetric _gcPauseMilliseconds;
    private readonly GaugeMetric _datagramsSent;
    private readonly GaugeMetric _datagramsReceived;
    private readonly GaugeMetric _bandwidthOut;
    private readonly GaugeMetric _bandwidthIn;
    private readonly CounterMetric _worldgenColumnsRequested;
    private readonly CounterMetric _worldgenColumnsGenerated;
    private readonly CounterMetric _worldgenColumnsLoaded;
    private readonly CounterMetric _worldgenColumnsFailed;
    private readonly CounterMetric _worldgenColumnsCoalesced;
    private readonly CounterMetric _worldgenColumnsCacheHit;
    private readonly CounterMetric _worldgenColumnsDropped;
    private readonly GaugeMetric _worldgenColumnsInFlight;
    private readonly TimingMetric _worldgenColumn;
    private readonly TimingMetric _worldgenSurface;
    private readonly TimingMetric _worldgenCaves;
    private readonly TimingMetric _worldgenFeatures;
    private readonly TimingMetric _worldgenPayload;
    private readonly TimingMetric _worldgenSampling;
    private readonly TimingMetric _worldgenEncode;
    private readonly TimingMetric _worldgenPreSpawnLoad;
    private readonly TimingMetric _worldgenPreSpawnPublish;
    private readonly CounterMetric _worldgenPreSpawnColumns;
    private readonly CounterMetric _worldgenPreSpawnBytes;
    private readonly TimingMetric _worldgenQueueWait;
    private readonly CounterMetric _worldgenQueueBackpressure;
    private readonly GaugeMetric _worldgenQueueDepth;
    private readonly GaugeMetric _worldgenQueuePeak;
    private long _lastSentBytes;
    private long _lastReceivedBytes;
    private int _sampleTicks;

    /// <summary>Units for the instruments the Meter publishes; metrics not listed are dimensionless counts.</summary>
    private static readonly Dictionary<string, string> MetricUnits = new(StringComparer.Ordinal)
    {
        ["tick.tps"] = "{milli-tps}", // stored as tps x 1000
        ["runtime.allocations.thread"] = "By",
        ["runtime.managed-bytes"] = "By",
        ["runtime.gc.pause-ms"] = "ms",
        ["network.packet-bytes.sent"] = "By",
        ["network.packet-bytes.received"] = "By",
        ["network.bandwidth.out-bytes-per-second"] = "By/s",
        ["network.bandwidth.in-bytes-per-second"] = "By/s",
    };

    private DiagnosticsMeter? _meter;

    /// <summary>
    /// Publishes the layout to <c>System.Diagnostics.Metrics</c> collectors (<c>dotnet-counters</c>, OpenTelemetry) until
    /// <see cref="Dispose"/>. The server process does this once at boot. Building diagnostics does not: a <c>Meter</c> is
    /// registered process-wide, and its instruments hold this runtime, so diagnostics that published on construction were never
    /// collected unless disposed, and every runtime a test or benchmark composed stayed alive for the rest of the process.
    /// </summary>
    public void PublishMeter() => _meter ??= new DiagnosticsMeter(Runtime, MetricUnits);

    /// <summary>Stops publishing to <c>System.Diagnostics.Metrics</c> collectors; the runtime itself keeps working.</summary>
    public void Dispose()
    {
        _meter?.Dispose();
        _meter = null;
    }

    public DiagnosticsRuntime Runtime { get; }
    public TimingMetric Tick { get; }
    public Zenith.Gameplay.Runtime.TickPacingMetrics Pacing { get; }
    public IReadOnlyDictionary<string, TimingMetric> Systems { get; }
    public DiagnosticsIncidentBuffer Incidents { get; }
    public WorldGenerationDiagnostics Worldgen { get; }

    public ServerRuntimeDiagnostics()
    {
        var builder = new DiagnosticsBuilder();
        Tick = builder.Timing("tick");
        Pacing = new Zenith.Gameplay.Runtime.TickPacingMetrics(builder.Timing("tick.wake-lateness"), builder.Counter("tick.skipped"));
        Systems = GameSystemAttribute.AllNames.ToDictionary(name => name, name => builder.Timing($"tick.system.{name}", "tick"), StringComparer.Ordinal);
        _overBudgetTicks = builder.Counter("tick.over-budget");
        _tps = builder.Gauge("tick.tps");
        _players = builder.Gauge("gameplay.players");
        _actors = builder.Gauge("gameplay.actors");
        _chunks = builder.Gauge("gameplay.chunks.overlays");
        _systems = builder.Gauge("gameplay.systems");
        _allocations = builder.Gauge("runtime.allocations.thread");
        _managedBytes = builder.Gauge("runtime.managed-bytes");
        _gen0 = builder.Gauge("runtime.gc.gen0");
        _gen1 = builder.Gauge("runtime.gc.gen1");
        _gen2 = builder.Gauge("runtime.gc.gen2");
        _gcPauseMilliseconds = builder.Gauge("runtime.gc.pause-ms");
        _packetsSent = builder.Counter("network.packets.sent");
        _packetsReceived = builder.Counter("network.packets.received");
        _packetBytesSent = builder.Counter("network.packet-bytes.sent");
        _packetBytesReceived = builder.Counter("network.packet-bytes.received");
        _datagramsSent = builder.Gauge("network.datagrams.sent");
        _datagramsReceived = builder.Gauge("network.datagrams.received");
        _bandwidthOut = builder.Gauge("network.bandwidth.out-bytes-per-second");
        _bandwidthIn = builder.Gauge("network.bandwidth.in-bytes-per-second");
        _worldgenColumnsRequested = builder.Counter("gameplay.worldgen.columns.requested");
        _worldgenColumnsGenerated = builder.Counter("gameplay.worldgen.columns.generated");
        _worldgenColumnsLoaded = builder.Counter("gameplay.worldgen.columns.loaded");
        _worldgenColumnsFailed = builder.Counter("gameplay.worldgen.columns.failed");
        _worldgenColumnsCoalesced = builder.Counter("gameplay.worldgen.columns.coalesced");
        _worldgenColumnsCacheHit = builder.Counter("gameplay.worldgen.columns.cache-hit");
        _worldgenColumnsDropped = builder.Counter("gameplay.worldgen.columns.dropped");
        _worldgenColumnsInFlight = builder.Gauge("gameplay.worldgen.columns.in-flight");
        _worldgenColumn = builder.Timing("gameplay.worldgen.column");
        _worldgenSurface = builder.Timing("gameplay.worldgen.column.surface");
        _worldgenCaves = builder.Timing("gameplay.worldgen.column.caves");
        _worldgenFeatures = builder.Timing("gameplay.worldgen.column.features");
        _worldgenPayload = builder.Timing("gameplay.worldgen.column.payload");
        _worldgenSampling = builder.Timing("gameplay.worldgen.column.sampling");
        _worldgenEncode = builder.Timing("gameplay.worldgen.column.encode");
        _worldgenPreSpawnLoad = builder.Timing("gameplay.worldgen.pre-spawn.load");
        _worldgenPreSpawnPublish = builder.Timing("gameplay.worldgen.pre-spawn.publish");
        _worldgenPreSpawnColumns = builder.Counter("gameplay.worldgen.pre-spawn.columns");
        _worldgenPreSpawnBytes = builder.Counter("gameplay.worldgen.pre-spawn.bytes");
        _worldgenQueueWait = builder.Timing("gameplay.worldgen.queue.wait");
        _worldgenQueueBackpressure = builder.Counter("gameplay.worldgen.queue.backpressure");
        _worldgenQueueDepth = builder.Gauge("gameplay.worldgen.queue.depth");
        _worldgenQueuePeak = builder.Gauge("gameplay.worldgen.queue.peak");
        Runtime = builder.Build();
        Incidents = new DiagnosticsIncidentBuffer(Runtime);
        Worldgen = new WorldGenerationDiagnostics(
            Runtime,
            _worldgenColumnsRequested,
            _worldgenColumnsGenerated,
            _worldgenColumnsLoaded,
            _worldgenColumnsFailed,
            _worldgenColumnsCoalesced,
            _worldgenColumnsCacheHit,
            _worldgenColumnsDropped,
            _worldgenColumnsInFlight,
            _worldgenColumn,
            _worldgenSurface,
            _worldgenCaves,
            _worldgenFeatures,
            _worldgenPayload,
            _worldgenSampling,
            _worldgenEncode,
            _worldgenPreSpawnLoad,
            _worldgenPreSpawnPublish,
            _worldgenPreSpawnColumns,
            _worldgenPreSpawnBytes,
            _worldgenQueueWait,
            _worldgenQueueBackpressure,
            _worldgenQueueDepth,
            _worldgenQueuePeak);
    }

    public TimingMetric System(string name) => Systems[name];

    public void RecordPacketSent(int count, int bytes)
    {
        Runtime.Increment(_packetsSent, count);
        Runtime.Increment(_packetBytesSent, bytes);
    }

    public void RecordPacketReceived(int bytes)
    {
        Runtime.Increment(_packetsReceived);
        Runtime.Increment(_packetBytesReceived, bytes);
    }

    public void RecordRuntimeHealth(
        TimeSpan elapsed, double tps, int players, int actors, int loadedColumns, int systems, TransportStatistics transport)
    {
        if (elapsed.TotalMilliseconds > 50d) Runtime.Increment(_overBudgetTicks);
        Runtime.Set(_tps, (long)Math.Round(tps * 1_000d));
        Runtime.Set(_players, players);
        Runtime.Set(_actors, actors);
        Runtime.Set(_chunks, loadedColumns);
        Runtime.Set(_systems, systems);
        Runtime.Set(_allocations, GC.GetAllocatedBytesForCurrentThread());
        Runtime.Set(_managedBytes, GC.GetTotalMemory(forceFullCollection: false));
        Runtime.Set(_gen0, GC.CollectionCount(0));
        Runtime.Set(_gen1, GC.CollectionCount(1));
        Runtime.Set(_gen2, GC.CollectionCount(2));
        Runtime.Set(_gcPauseMilliseconds, (long)GC.GetTotalPauseDuration().TotalMilliseconds);
        Runtime.Set(_datagramsSent, transport.SentDatagrams);
        Runtime.Set(_datagramsReceived, transport.ReceivedDatagrams);

        var seconds = Math.Max(elapsed.TotalSeconds, double.Epsilon);
        var sentBytes = transport.SentBytes;
        var receivedBytes = transport.ReceivedBytes;
        Runtime.Set(_bandwidthOut, (long)((sentBytes - _lastSentBytes) / seconds));
        Runtime.Set(_bandwidthIn, (long)((receivedBytes - _lastReceivedBytes) / seconds));
        _lastSentBytes = sentBytes;
        _lastReceivedBytes = receivedBytes;

        var slowTick = elapsed.TotalMilliseconds > 50d;
        if (slowTick || ++_sampleTicks % 20 == 0)
            Incidents.Record(DateTimeOffset.UtcNow);
    }
}
