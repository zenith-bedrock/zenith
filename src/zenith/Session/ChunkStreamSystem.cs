using Zenith.Event;
using Zenith.Gameplay.Replication;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Channels;
using Zenith.Gameplay.Runtime;
using Zenith.Protocol;
using Zenith.Player;
using Zenith.Session.Handler;
using Zenith.World;

namespace Zenith.Session;

/// <summary>
/// Emite colunas flat novas quando o jogador muda de chunk / tem buracos no disco de view.
/// I/O de coluna é async (não bloqueia o tick); conclusões retornam pela fila do tracker e só
/// são validadas/transmitidas no tick.
/// Colunas fora do raio são esquecidas quando o centro muda para o cliente poder
/// revalidar overlays após unload (smoke 6) — não é VisibilitySystem.
/// It lives in the Session layer, not in Gameplay: it is the transport-side pipeline that gets a client from "joining" to "in
/// game" (wire order channels, the spawn-ready barrier, session handlers) and keeps streaming columns to it afterwards.
/// </summary>
[GameSystem("chunk-stream")]
sealed class ChunkStreamSystem : IGameSystem
{
    /// <summary>Máximo de novos loads iniciados por jogador por tick (anti-burst).</summary>
    public const int MaxStartsPerTick = 8;
    /// <summary>Maximum ready-spawn LevelChunk packets published by one player in one tick.</summary>
    public const int MaxPreSpawnColumnsPerTick = 32;
    /// <summary>Maximum completed post-spawn columns transmitted by one player in one tick.</summary>
    public const int MaxCompletedStreamsPerTick = 4;

    private readonly World.World _world;
    private readonly WorldGenerationDiagnostics? _generationDiagnostics;
    private readonly List<(int X, int Z)> _knownScratch = new();
    private readonly Dictionary<global::Zenith.Player.Player, PreSpawnPublication> _preSpawnPublications = new();
    private readonly List<global::Zenith.Player.Player> _stalePreSpawnScratch = new();

    public ChunkStreamSystem(World.World world, WorldGenerationDiagnostics? generationDiagnostics = null)
    {
        _world = world;
        _generationDiagnostics = generationDiagnostics;
    }
    public void Tick(GameClock clock, IReadOnlyList<global::Zenith.Player.Player> online)
    {
        _ = clock;
        // Before the empty check: the last player leaving mid-join must still release what its join acquired.
        RemoveOfflinePreSpawnPublications(online);
        if (online.Count == 0) return;

        foreach (var player in online)
        {
            StartPendingPreSpawn(player);
            PumpPreSpawnPublication(player);
            while (player.Session.TryConsumePublishedColumn(out var published))
                if (player.Chunks.Knows(published.X, published.Z))
                {
                    ColumnSend.EmitFloorDropsInColumn(player.Session, _world, published.X, published.Z);
                    ColumnSend.EmitExperienceOrbsInColumn(player.Session, _world, published.X, published.Z);
                    ColumnSend.EmitChestActorsInColumn(player.Session, _world, published.X, published.Z);
                }
            ApplySpawnReady(player, online, clock.CurrentTick);
            player.Chunks.ApplyPendingRadius();
            DrainCompletedStreams(player);
            if (!player.IsInGame && !player.IsSpawning) continue;
            // A pre-spawn publication release early (ADR §111 spawn-ready barrier) sets IsSpawning
            // while its own PreSpawnLoad is still streaming the remainder of the view in the
            // background. The regular per-tick view-streaming block below exists for post-load
            // re-streaming (the player moving to newly-visible chunks) — running it concurrently
            // with an active pre-spawn publication would TryBegin the same still-loading
            // coordinates a second time, double-publishing them through two separate budgets.
            if (_preSpawnPublications.ContainsKey(player)) continue;
            var radius = player.Chunks.Radius;
            if (radius < 0) continue;

            if (player.Chunks.NeedsColumnResync)
            {
                player.Chunks.CopyKnown(_knownScratch);
                ColumnSend.ResyncColumns(player.Session, _world, _knownScratch);
                player.Chunks.NeedsColumnResync = false;
            }

            var cx = PlayerChunkTracker.BlockToChunk(player.PositionX);
            var cz = PlayerChunkTracker.BlockToChunk(player.PositionZ);

            if (player.Chunks.PublisherCenterChanged(cx, cz))
            {
                var forgotten = player.Chunks.ForgetOutsideRadius(cx, cz, radius);
                foreach (var (fx, fz) in forgotten)
                    _world.ChunkResidency.Release(fx, fz);
                player.Session.Protocol.World.SendChunkPublisher(
                    blockX: (int)Math.Floor(player.PositionX),
                    blockY: (int)Math.Floor(player.PositionY),
                    blockZ: (int)Math.Floor(player.PositionZ),
                    radiusBlocks: Math.Max(radius, 0) * 16);
                player.Session.Context.Logger.Info(
                    $"ChunkStream publisher → chunk {cx},{cz} radius={radius} for {player.Username}");
            }

            var started = 0;
            PlayerChunkTracker.ForEachInSquare(cx, cz, radius, (x, z) =>
            {
                if (started >= MaxStartsPerTick) return;
                if (!player.Chunks.TryBegin(x, z, out var epoch)) return;
                _world.ChunkResidency.Acquire(x, z);
                started++;
                StartStream(player, x, z, epoch);
            });

            if (started > 0)
            {
                player.Session.Context.Logger.Info(
                    $"ChunkStream starting {started} columns near {cx},{cz} for {player.Username}");
            }
        }
    }

    private void StartStream(global::Zenith.Player.Player player, int chunkX, int chunkZ, int epoch)
    {
        player.Session.Context.Logger.Debug(
            $"ChunkStream start @ {chunkX},{chunkZ} for {player.Username}");
        _ = StreamAsync(player.Chunks, chunkX, chunkZ, epoch);
    }

    private static void ApplySpawnReady(
        global::Zenith.Player.Player player,
        IReadOnlyList<global::Zenith.Player.Player> online,
        ulong tick)
    {
        if (!player.Intents.TryConsumeSpawnReady())
            return;

        if (!player.IsSpawning || player.IsInGame || player.Session.IsClosed)
            return;

        player.Session.Context.Logger.Info($"{player.Username} finished spawning; entering in-game phase.");
        PlayerVisibility.AnnounceJoin(player, online);
        player.Session.Protocol.Inventory.SendInventoryContent(player.Inventory);
        player.Session.Protocol.Inventory.SendUiInventoryContent(player);
        player.Session.Protocol.Inventory.SendArmorContent(player.Inventory);
        player.Session.Protocol.Inventory.SendOffhandContent(player.Inventory);
        // The loop owns the player's place in the world (ADR §183).
        player.IsSpawning = false;
        player.IsInGame = true;
        // Catch-up overlays placed while we were PreSpawn/SpawnResponse (§14).
        player.Chunks.NeedsColumnResync = true;
        player.Session.SetHandler(new InGameSessionHandler());
        player.Session.Context.Logger.Info($"{player.Username} is now in-game.");

        // Only now is the player part of the world: observers hear about it once, from the owner, as values.
        player.Session.Context.EventBus.Publish(new PlayerEnteredWorld(player.Uuid, player.Username, player.RuntimeId, tick));
    }

    private void StartPendingPreSpawn(global::Zenith.Player.Player player)
    {
        if (!player.Chunks.TryConsumePreSpawnRequest(out var request))
            return;

        var readyRadius = Math.Min(request.ViewRadius, player.Session.Context.Config.World.SpawnReadyRadius);
        var snapshot = new PlayerChunkTracker.PreSpawnSnapshot(
            request.ViewRadius,
            readyRadius,
            PlayerChunkTracker.BlockToChunk(player.PositionX),
            PlayerChunkTracker.BlockToChunk(player.PositionZ),
            (int)MathF.Floor(player.PositionX),
            (int)MathF.Floor(player.PositionY),
            (int)MathF.Floor(player.PositionZ));
        player.Chunks.Radius = request.ViewRadius;

        // ADR §114 — acquire residency for the whole pre-spawn square up front, before
        // StreamRadiusAsync (and the hydration it triggers) starts below. RememberMany's own
        // Acquire (further down, per column as it's dequeued) would otherwise leave every one of
        // these chunks hydrated-but-zero-viewers for however many ticks the publish budget takes to
        // drain them all — a window a same-tick eviction sweep could (rarely, harmlessly, but
        // needlessly) evict a chunk mid-join. Acquiring the exact same square here closes it.
        PlayerChunkTracker.ForEachInSquare(
            snapshot.CenterChunkX, snapshot.CenterChunkZ, request.ViewRadius,
            (x, z) => _world.ChunkResidency.Acquire(x, z));

        var readyColumnCount = (readyRadius * 2 + 1) * (readyRadius * 2 + 1);
        var viewColumnCount = (request.ViewRadius * 2 + 1) * (request.ViewRadius * 2 + 1);
        player.Session.Context.Logger.Info(
            $"PreSpawn streaming view radius {request.ViewRadius} ({viewColumnCount} columns), " +
            $"spawn-ready radius {readyRadius} ({readyColumnCount} central columns) " +
            $"for {player.Username} @ chunk {snapshot.CenterChunkX},{snapshot.CenterChunkZ}…");
        var load = new PreSpawnLoad(snapshot);
        _preSpawnPublications[player] = new PreSpawnPublication(load);
        _ = LoadPreSpawnAsync(load);
    }

    private async Task LoadPreSpawnAsync(PreSpawnLoad load)
    {
        var watch = Stopwatch.StartNew();
        var diagnosticsScope = _generationDiagnostics is null
            ? default
            : _generationDiagnostics.BeginPreSpawnLoad();
        using (diagnosticsScope)
        {
            try
            {
                await foreach (var column in _world.StreamRadiusAsync(
                                   load.Snapshot.CenterChunkX,
                                   load.Snapshot.CenterChunkZ,
                                   load.Snapshot.ViewRadius,
                                   load.CancellationToken).ConfigureAwait(false))
                    await load.Writer.WriteAsync(column, load.CancellationToken).ConfigureAwait(false);

                watch.Stop();
                load.Complete(null, watch.ElapsedMilliseconds);
            }
            catch (Exception ex)
            {
                watch.Stop();
                load.Complete(ex, watch.ElapsedMilliseconds);
            }
        }
    }

    private void PumpPreSpawnPublication(global::Zenith.Player.Player player)
    {
        if (!_preSpawnPublications.TryGetValue(player, out var publication))
            return;

        if (player.Session.IsClosed
            || (player.IsInGame && !publication.SpawnReleased)
            || (player.IsSpawning && !publication.SpawnReleased))
        {
            publication.Load.Cancel();
            EndPublication(player, publication);
            return;
        }

        PumpStreamingPreSpawn(player, publication);
    }

    private void PumpStreamingPreSpawn(
        global::Zenith.Player.Player player,
        PreSpawnPublication publication)
    {
        var load = publication.Load;
        var session = player.Session;
        var diagnosticsScope = _generationDiagnostics is null
            ? default
            : _generationDiagnostics.BeginPreSpawnPublish();
        using (diagnosticsScope)
        {
            var snapshot = load.Snapshot;
            if (!publication.PublisherSent)
            {
                session.Protocol.World.SendChunkPublisher(
                    snapshot.BlockX, snapshot.BlockY, snapshot.BlockZ,
                    radiusBlocks: Math.Max(snapshot.ViewRadius, 0) * 16);
                _ = player.Chunks.PublisherCenterChanged(snapshot.CenterChunkX, snapshot.CenterChunkZ);
                publication.PublisherSent = true;
            }

            var columnsSent = 0;
            var publishBudget = Math.Min(
                MaxPreSpawnColumnsPerTick,
                session.Context.Config.World.PreSpawnColumnsPerTick);
            while (columnsSent < publishBudget)
            {
                if (!publication.HasPendingColumn)
                {
                    if (!load.Reader.TryRead(out var pendingColumn))
                        break;
                    publication.PendingColumn = pendingColumn;
                }

                publication.HasPendingColumn = true;
                var orderChannel = publication.SpawnReleased
                    ? NetworkSession.WorldStreamOrderChannel
                    : NetworkSession.DefaultOrderChannel;
                if (!session.QueueWorldColumn(publication.PendingColumn, orderChannel, out var sequence))
                    return;

                var column = publication.PendingColumn;
                publication.HasPendingColumn = false;
                publication.ColumnIndex++;
                publication.LastQueuedSequence = sequence;
                if (Math.Abs(column.Coord.X - snapshot.CenterChunkX) <= snapshot.ReadyRadius
                    && Math.Abs(column.Coord.Z - snapshot.CenterChunkZ) <= snapshot.ReadyRadius)
                {
                    publication.ReadyColumnsQueued++;
                    if (publication.ReadyColumnsQueued >= publication.ReadyColumnsRequired)
                        publication.ReadyBarrierSequence = sequence;
                }
                // Residency for this coord was already acquired up front in StartPendingPreSpawn
                // (the whole pre-spawn square, before streaming/hydration started) — RememberMany
                // here only updates _known, no separate Acquire.
                player.Chunks.RememberMany([(column.Coord.X, column.Coord.Z)]);
                publication.PayloadBytes += column.GetWire().Payload.LongLength;
                publication.Envelopes++;
                _generationDiagnostics?.RecordPreSpawnPublished(1, column.GetWire().Payload.LongLength);
                columnsSent++;
            }

            if (load.Error is not null)
            {
                player.Session.Context.Logger.Error(
                    $"PreSpawn chunk load failed for {player.Username}: {load.Error}");
                if (!publication.SpawnReleased)
                {
                    load.Cancel();
                    EndPublication(player, publication);
                    player.Session.Disconnect();
                }
                else
                {
                    EndPublication(player, publication);
                    load.Dispose();
                }
                return;
            }

            if (!publication.SpawnReleased)
            {
                if (publication.ReadyBarrierSequence == 0
                    || session.WorldStreamCompletedThrough < publication.ReadyBarrierSequence)
                    return;

                session.Protocol.World.SendWorldSpawnPosition(snapshot.BlockX, snapshot.BlockY, snapshot.BlockZ);
                session.Protocol.Inventory.SendInventoryContent(player.Inventory);
                session.Protocol.Inventory.SendUiInventoryContent(player);
                session.Protocol.Inventory.SendArmorContent(player.Inventory);
                session.Protocol.Inventory.SendOffhandContent(player.Inventory);
                session.Protocol.Entity.SendSelectedHotbarSlot(player.SelectedHotbarSlot);
                session.Protocol.Entity.SendMovePlayerTeleport(
                    (ulong)player.RuntimeId,
                    player.PositionX, player.PositionY, player.PositionZ,
                    player.Pitch, player.Yaw, player.HeadYaw);
                session.Protocol.World.SendSpawnComplete();
                session.Protocol.World.SendWeather(session.Context.World.Weather.Raining, session.Context.World.Weather.Thunder);
                publication.SpawnReleased = true;
                session.Context.Logger.Info(
                    $"PreSpawn readiness reached for {player.Username}: " +
                    $"{publication.ReadyColumnsQueued}/{publication.ReadyColumnsRequired} central columns, " +
                    $"{publication.ColumnIndex} columns queued; continuing view stream in background " +
                    $"(load {load.LoadElapsedMilliseconds} ms)");
                player.IsSpawning = true;
                session.SetHandler(new SpawnResponseSessionHandler());
            }

            if (load.Reader.Completion.IsCompleted
                && !publication.HasPendingColumn
                && session.WorldStreamIdle)
            {
                EndPublication(player, publication);
                load.Dispose();
            }
        }
    }

    private void RemoveOfflinePreSpawnPublications(IReadOnlyList<global::Zenith.Player.Player> online)
    {
        if (_preSpawnPublications.Count == 0)
            return;

        _stalePreSpawnScratch.Clear();
        foreach (var player in _preSpawnPublications.Keys)
        {
            if (!online.Contains(player))
                _stalePreSpawnScratch.Add(player);
        }

        foreach (var player in _stalePreSpawnScratch)
        {
            if (!_preSpawnPublications.TryGetValue(player, out var publication)) continue;
            publication.Load.Cancel();
            EndPublication(player, publication);
        }
    }

    /// <summary>
    /// Every terminal path of a pre-spawn publication ends here. <see cref="StartPendingPreSpawn"/> acquired residency for the
    /// whole view square up front; the columns that were published are now the player's known set (released by the regular
    /// streaming or on departure), so the rest is released here. Without this an aborted join kept those columns viewed forever
    /// (ADR §183).
    /// </summary>
    private void EndPublication(global::Zenith.Player.Player player, PreSpawnPublication publication)
    {
        _preSpawnPublications.Remove(player);
        var snapshot = publication.Load.Snapshot;
        PlayerChunkTracker.ForEachInSquare(snapshot.CenterChunkX, snapshot.CenterChunkZ, snapshot.ViewRadius, (x, z) =>
        {
            if (!player.Chunks.Knows(x, z))
                _world.ChunkResidency.Release(x, z);
        });
    }

    private sealed class PreSpawnPublication
    {
        public PreSpawnPublication(PreSpawnLoad load)
        {
            Load = load;
            ReadyColumnsRequired = (load.Snapshot.ReadyRadius * 2 + 1) * (load.Snapshot.ReadyRadius * 2 + 1);
        }

        public PreSpawnLoad Load { get; }
        public bool PublisherSent { get; set; }
        public int ColumnIndex { get; set; }
        public long PayloadBytes { get; set; }
        public int Envelopes { get; set; }
        public bool HasPendingColumn { get; set; }
        public WorldColumn PendingColumn { get; set; } = null!;
        public int ReadyColumnsRequired { get; }
        public int ReadyColumnsQueued { get; set; }
        public long ReadyBarrierSequence { get; set; }
        public long LastQueuedSequence { get; set; }
        public bool SpawnReleased { get; set; }
    }

    private sealed class PreSpawnLoad : IDisposable
    {
        private readonly CancellationTokenSource _shutdown = new();

        public PreSpawnLoad(PlayerChunkTracker.PreSpawnSnapshot snapshot)
        {
            Snapshot = snapshot;
            var channel = Channel.CreateBounded<WorldColumn>(new BoundedChannelOptions(32)
            {
                FullMode = BoundedChannelFullMode.Wait,
                SingleReader = true,
                SingleWriter = true,
                AllowSynchronousContinuations = false
            });
            Reader = channel.Reader;
            Writer = channel.Writer;
        }

        public PlayerChunkTracker.PreSpawnSnapshot Snapshot { get; }
        public ChannelReader<WorldColumn> Reader { get; }
        public ChannelWriter<WorldColumn> Writer { get; }
        public CancellationToken CancellationToken => _shutdown.Token;
        public Exception? Error { get; private set; }
        public long LoadElapsedMilliseconds { get; private set; }

        public void Complete(Exception? error, long elapsedMilliseconds)
        {
            Error = error;
            LoadElapsedMilliseconds = elapsedMilliseconds;
            Writer.TryComplete(error);
        }

        public void Cancel() => _shutdown.Cancel();

        public void Dispose()
        {
            _shutdown.Cancel();
            _shutdown.Dispose();
        }
    }

    private async Task StreamAsync(PlayerChunkTracker tracker, int chunkX, int chunkZ, int epoch)
    {
        try
        {
            var column = await _world.GetOrCreateColumnAsync(chunkX, chunkZ).ConfigureAwait(false);
            tracker.CompleteStream(chunkX, chunkZ, epoch, column);
        }
        catch (Exception ex)
        {
            tracker.FailStream(chunkX, chunkZ, epoch, ex.Message);
        }
    }

    private void DrainCompletedStreams(global::Zenith.Player.Player player)
    {
        var tracker = player.Chunks;
        var published = 0;
        var publishBudget = Math.Min(
            MaxCompletedStreamsPerTick,
            player.Session.Context.Config.World.ChunkStreamColumnsPerTick);
        while (published < publishBudget && tracker.TryConsumeCompletedStream(out var completion))
        {
            if (!tracker.IsStreamCurrent(completion.ChunkX, completion.ChunkZ, completion.Epoch))
                continue;

            if (!completion.Succeeded)
            {
                if (tracker.TryAbandon(completion.ChunkX, completion.ChunkZ, completion.Epoch))
                {
                    _world.ChunkResidency.Release(completion.ChunkX, completion.ChunkZ);
                    player.Session.Context.Logger.Warning(
                        $"Chunk stream failed for {player.Username} @ {completion.ChunkX},{completion.ChunkZ}: {completion.Error}");
                }
                continue;
            }

            if (!player.IsInGame && !player.IsSpawning)
            {
                if (tracker.TryAbandon(completion.ChunkX, completion.ChunkZ, completion.Epoch))
                    _world.ChunkResidency.Release(completion.ChunkX, completion.ChunkZ);
                continue;
            }

            if (!player.Session.QueueWorldColumn(completion.Column!, NetworkSession.WorldStreamOrderChannel))
            {
                if (tracker.TryAbandon(completion.ChunkX, completion.ChunkZ, completion.Epoch))
                {
                    _world.ChunkResidency.Release(completion.ChunkX, completion.ChunkZ);
                    _generationDiagnostics?.RecordDropped();
                }
                continue;
            }

            published++;
        }
    }
}
