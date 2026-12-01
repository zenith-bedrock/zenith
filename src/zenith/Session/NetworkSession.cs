using Zenith.Player;
using Zenith.Gameplay.Replication;
using System.Buffers;
using System.IO.Compression;
using System.Threading.Channels;
using Zenith.Event;
using Zenith.Packets;
using Zenith.Protocol;
using Zenith.Server;
using Zenith.Session.Handler;
using Zenith.Binary;
using Zenith.World;
using Zenith.Network;

namespace Zenith.Session;

/// <summary>
/// Sessão de protocolo Bedrock de um cliente conectado, sentada em cima de um transporte
/// de jogo. Representa estado da conexão/rede; outbound tipado fica em
/// <see cref="Protocol"/>. Estado de jogo (Player, etc.) vive fora e não fala com nenhum transporte concreto.
///
/// Dona do <see cref="ISessionHandler"/> ativo.
/// </summary>
class NetworkSession : Zenith.Gameplay.Ports.IClientChannel
{
    private const int WorldStreamQueueCapacity = 64;
    private readonly Channel<WorldStreamWork> _worldStreamQueue =
        Channel.CreateBounded<WorldStreamWork>(new BoundedChannelOptions(WorldStreamQueueCapacity)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = true,
            SingleWriter = false,
            AllowSynchronousContinuations = false
        });
    private readonly CancellationTokenSource _worldStreamShutdown = new();
    private readonly Channel<ChunkCoord> _publishedWorldColumns = Channel.CreateBounded<ChunkCoord>(
        new BoundedChannelOptions(WorldStreamQueueCapacity) { SingleReader = true, SingleWriter = true });
    private readonly Task _worldStreamWorker;
    private int _pendingWorldStreamColumns;
    private long _nextWorldStreamSequence;
    private long _completedWorldStreamSequence;

    private readonly IGameTransportConnection _transport;
    internal IGameTransportConnection Transport => _transport;
    public string EndPoint => _transport.EndPoint;
    public bool IsClosed => _transport.IsClosed;
    public bool HasGameIdentity { get => _transport.HasGameIdentity; set => _transport.HasGameIdentity = value; }
    public bool RequiresTransportIdentityBinding => _transport.RequiresTransportIdentityBinding;
    public TransportIdentity? TransportIdentity => _transport.TransportIdentity;
    public ServerContext Context { get; }
    public BedrockProtocol Protocol { get; }

    // The gameplay-facing view of this connection (see IClientChannel): the protocol modules, behind ports.
    string Zenith.Gameplay.Ports.IClientChannel.Xuid => Profile.Xuid;
    Zenith.Gameplay.Ports.IEntityChannel Zenith.Gameplay.Ports.IClientChannel.Entity => Protocol.Entity;
    Zenith.Gameplay.Ports.IInventoryChannel Zenith.Gameplay.Ports.IClientChannel.Inventory => Protocol.Inventory;
    Zenith.Gameplay.Ports.IWorldChannel Zenith.Gameplay.Ports.IClientChannel.World => Protocol.World;
    Zenith.Gameplay.Ports.IChatChannel Zenith.Gameplay.Ports.IClientChannel.Chat => Protocol.Chat;
    Zenith.Gameplay.Ports.IUiChannel Zenith.Gameplay.Ports.IClientChannel.Ui => Protocol.Ui;

    /// <summary>Só deixa de ser null depois que o LoginSessionHandler valida a identidade.</summary>
    public Player.Player? Player { get; set; }

    /// <summary>
    /// Join/mid-game skin wire DTO (Packets). Null until ClientData parse or mid-game
    /// PlayerSkin. Lives on Session — not Player — so domain never references Packets (ADR §49).
    /// </summary>
    public SerializedSkin? Skin { get; set; }

    /// <summary>Whether peers are told this skin is trusted (PlayerList, PlayerSkin); decided by the server (ADR §208).</summary>
    public bool SkinTrusted { get; set; }

    /// <summary>GameLoop only: the latest skin change waiting for the relay cooldown (ADR §208).</summary>
    internal SkinRelayRequest? PendingSkin { get; set; }

    /// <summary>GameLoop only: the tick of the last skin relay, null before the first.</summary>
    internal ulong? LastSkinTick { get; set; }

    /// <summary>
    /// Join identity / device fields for PlayerList, AddPlayer, chat (ADR §59).
    /// </summary>
    public ClientProfile Profile { get; set; } = ClientProfile.Empty;

    public byte CompressionAlgorithm { get; set; } = PacketCompression.NONE;

    /// <summary>Pending skin/emote relays a client may queue between two ticks; more are dropped (they are cosmetic).</summary>
    internal const int MaxPendingPeerRelays = 8;
    private readonly System.Collections.Concurrent.ConcurrentQueue<PeerRelayRequest> _peerRelays = new();
    private int _pendingPeerRelays;

    /// <summary>Network handoff: a decoded skin or emote for <see cref="PeerRelaySystem"/> to relay on the loop (ADR §183).</summary>
    internal bool QueuePeerRelay(PeerRelayRequest request)
    {
        if (Interlocked.Increment(ref _pendingPeerRelays) > MaxPendingPeerRelays)
        {
            Interlocked.Decrement(ref _pendingPeerRelays);
            return false;
        }
        _peerRelays.Enqueue(request);
        return true;
    }

    /// <summary>GameLoop only.</summary>
    internal bool TryTakePeerRelay(out PeerRelayRequest request)
    {
        if (!_peerRelays.TryDequeue(out request!)) return false;
        Interlocked.Decrement(ref _pendingPeerRelays);
        return true;
    }

    /// <summary>Evita dois CompleteSpawnAsync se o cliente reenviar RequestChunkRadius.</summary>
    public int PreSpawnLoadStarted;

    // Read by the receive thread for every packet; switched by the receive thread (login, resource packs) or the game loop (spawn).
    // A handler carries no gameplay state, so the switch is one atomic reference swap (ADR §183).
    private volatile ISessionHandler _handler;

    public NetworkSession(IGameTransportConnection transport, ISessionHandler initialHandler, ServerContext context)
    {
        _transport = transport;
        Context = context;
        Protocol = new BedrockProtocol(this);
        _handler = initialHandler;
        _worldStreamWorker = Task.Run(ProcessWorldStreamAsync);
    }

    /// <summary>
    /// Enqueues an already-decided column for off-tick LevelChunk encoding/compression and
    /// transmission. The bounded queue is deliberately specific to the post-spawn world stream;
    /// latency-sensitive gameplay remains on the owning tick and default channel.
    /// </summary>
    internal bool QueueWorldColumn(WorldColumn column, byte orderChannel)
        => QueueWorldColumn(column, orderChannel, out _);

    internal bool QueueWorldColumn(WorldColumn column, byte orderChannel, out long sequence)
    {
        sequence = Interlocked.Increment(ref _nextWorldStreamSequence);
        Interlocked.Increment(ref _pendingWorldStreamColumns);
        if (_worldStreamQueue.Writer.TryWrite(new WorldStreamWork(column, orderChannel, sequence)))
            return true;

        Interlocked.Decrement(ref _pendingWorldStreamColumns);
        sequence = 0;
        return false;
    }

    internal bool WorldStreamIdle => Volatile.Read(ref _pendingWorldStreamColumns) == 0;
    internal long WorldStreamCompletedThrough => Volatile.Read(ref _completedWorldStreamSequence);
    internal bool TryConsumePublishedColumn(out ChunkCoord coord) => _publishedWorldColumns.Reader.TryRead(out coord);

    private readonly System.Collections.Concurrent.ConcurrentDictionary<ChunkCoord, int> _sentColumnVersions = new();

    /// <summary>Remembers which <see cref="WorldColumn.EditVersion"/> of a column this client was last sent.</summary>
    internal void RecordColumnSent(ChunkCoord coord, int version) => _sentColumnVersions[coord] = version;

    /// <summary>True when the client has this column at exactly <paramref name="version"/>.</summary>
    internal bool HasColumnVersion(ChunkCoord coord, int version) =>
        _sentColumnVersions.TryGetValue(coord, out var sent) && sent == version;

    private async Task ProcessWorldStreamAsync()
    {
        try
        {
            await foreach (var work in _worldStreamQueue.Reader
                               .ReadAllAsync(_worldStreamShutdown.Token)
                               .ConfigureAwait(false))
            {
                try
                {
                    ColumnSend.EmitToSession(this, work.Column, work.OrderChannel);
                    await _publishedWorldColumns.Writer.WriteAsync(work.Column.Coord, _worldStreamShutdown.Token).ConfigureAwait(false);
                    Volatile.Write(ref _completedWorldStreamSequence, work.Sequence);
                }
                finally
                {
                    Interlocked.Decrement(ref _pendingWorldStreamColumns);
                }
            }
        }
        catch (OperationCanceledException) when (_worldStreamShutdown.IsCancellationRequested)
        {
            // Session teardown cancels pending bulk world transmission.
        }
        catch (Exception exception)
        {
            Context.Logger.Error($"World stream worker failed: {exception}");
        }
    }

    /// <summary>
    /// Synchronous teardown (called from <see cref="HandleClose"/>, which cannot await): signal
    /// cancellation now, dispose the CTS once the worker has actually observed it and exited —
    /// disposing immediately would race the worker's still-in-flight read of <c>_shutdown.Token</c>.
    /// </summary>
    private void StopWorldStreamWorker()
    {
        _worldStreamQueue.Writer.TryComplete();
        _worldStreamShutdown.Cancel();
        _ = _worldStreamWorker.ContinueWith(
            static (_, state) => ((CancellationTokenSource)state!).Dispose(),
            _worldStreamShutdown,
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    private readonly record struct WorldStreamWork(WorldColumn Column, byte OrderChannel, long Sequence);

    /// <summary>
    /// Switches the connection state. Handlers have no lifecycle hooks: the player's place in the world (<c>IsSpawning</c>,
    /// <c>IsInGame</c>) is written by the game loop, not by the handler that happens to be active (ADR §183).
    /// </summary>
    public void SetHandler(ISessionHandler handler) => _handler = handler;

    /// <summary>Whether <paramref name="handler"/> is the one inbound packets go to now.</summary>
    internal bool IsHandledBy(ISessionHandler handler) => ReferenceEquals(_handler, handler);

    // A chunk radius the client asked for before the world entry (-1: none). Some clients (Cinnabar) send RequestChunkRadius as soon
    // as they complete the pack stage, before StartGame; the loop's world entry applies it right after switching to pre-spawn.
    private int _earlyChunkRadius = -1;

    /// <summary>Keeps the latest radius requested before the world entry (network thread).</summary>
    internal void HoldEarlyChunkRadius(int radius) => Volatile.Write(ref _earlyChunkRadius, Math.Max(0, radius));

    /// <summary>Takes the held radius, if any; exactly one caller gets it.</summary>
    internal bool TryTakeEarlyChunkRadius(out int radius)
    {
        radius = Interlocked.Exchange(ref _earlyChunkRadius, -1);
        return radius >= 0;
    }

    /// <summary>
    /// Default channel: the join sequence (StartGame + PreSpawn's <c>PublishChunks</c> batch) plus
    /// every latency-sensitive gameplay packet (moves, Death/Respawn, chat, UI, …). Must stay ordered
    /// relative to StartGame: <see cref="IGameTransportConnection.SendGameBatch"/> is reliable and ordered per channel,
    /// and StartGame (hash flag) must precede LevelChunk or the client decodes FNV palette ids as legacy ids → empty skybox.
    /// </summary>
    internal const byte DefaultOrderChannel = 0;

    /// <summary>
    /// Bulk terrain retains its bounded worker/budgets but shares Bedrock's ordered lane (ADR §151).
    /// A client with a single RakNet ordering queue otherwise discards channel-1 columns whose
    /// independent order indexes collide with the already-consumed channel-0 stream.
    /// </summary>
    internal const byte WorldStreamOrderChannel = DefaultOrderChannel;
    /// <summary>Envelope de envio usado apenas pelos módulos <c>*Protocol</c> nesta assembly.</summary>
    internal void SendDataPacket(params IEncodable[] packets) =>
        SendDataPacket(GameTransportPriority.Normal, CompressionAlgorithm, DefaultOrderChannel, packets);

    internal void SendDataPacket(byte orderChannel, params IEncodable[] packets) =>
        SendDataPacket(GameTransportPriority.Normal, CompressionAlgorithm, orderChannel, packets);

    internal void SendDataPacket(GameTransportPriority priority, byte compression, params IEncodable[] packets) =>
        SendDataPacket(priority, compression, DefaultOrderChannel, packets);

    internal void SendDataPacket(
        GameTransportPriority priority, byte compression, byte orderChannel, params IEncodable[] packets)
    {
        // packetNames does a LINQ Select + string.Join per call — method arguments are evaluated
        // eagerly regardless of whether Debug logging is enabled, so without this guard every single
        // outbound send pays for it even when nothing will ever be printed (Phase XXVII).
        if (Context.Logger.IsDebugEnabled)
        {
            var packetNames = string.Join(", ", packets.Select(DescribeOutboundPacket));
            Context.Logger.Debug($"Protocol outbound -> {_transport.EndPoint} channel={orderChannel} {packetNames}");
        }

        var gamePacket = new GamePacket
        {
            Compression = compression,
            CompressionThreshold = Context.Config.Network.CompressionThreshold,
            Packets = new List<IEncodable>(packets)
        };

        var batch = gamePacket.EncodeOwned(_transport.IncludesGamePacketIdentifier);
        Context.Diagnostics.RecordPacketSent(packets.Length, batch.Length);
        _transport.SendGameBatch(batch, priority, orderChannel);
    }

    private static string DescribeOutboundPacket(IEncodable packet) => packet switch
    {
        AddActorPacket actor =>
            $"AddActorPacket(0x{actor.Id:X}, type={actor.EntityType}, uid={actor.EntityUniqueId}, rid={actor.EntityRuntimeId}, attrs=none)",
        UpdateAttributesPacket attributes =>
            $"UpdateAttributesPacket(0x{attributes.Id:X}, rid={attributes.ActorRuntimeId}, attrs={string.Join('|', attributes.Attributes.Select(attribute => attribute.Name))})",
        PlayerListPacket players => DescribePlayerList(players),
        InventoryContentPacket inventory =>
            $"InventoryContentPacket(0x{inventory.Id:X}, window={inventory.WindowId}, slots={inventory.Slots.Length}, nonAir={inventory.Slots.Count(slot => slot.NetworkId != 0)})",
        _ => $"{packet.GetType().Name}(0x{packet.Id:X})"
    };

    private static string DescribePlayerList(PlayerListPacket packet)
    {
        var skin = packet.Entries.FirstOrDefault(entry => entry.Skin is not null).Skin;
        var skinSummary = skin is { } value
            ? $"skin={value.Image.Width}x{value.Image.Height}/{value.Image.Data?.Length ?? 0}B persona={value.PersonaPieces?.Length ?? 0} tint={value.TintPieces?.Length ?? 0} anim={value.Animations?.Length ?? 0}"
            : $"rgbaFallback={packet.Entries.Count(entry => entry.SkinRgba is { Length: > 0 })}";
        return $"PlayerListPacket(0x{packet.Id:X}, type={(packet.Type == PlayerListPacket.TypeAdd ? "add" : "remove")}, entries={packet.Entries.Length}, {skinSummary})";
    }

    public void Disconnect() => _transport.Disconnect();

    /// <summary>
    /// Bedrock DisconnectPacket + flush outbound frames, then transport close.
    /// Idempotent if the transport is already closed.
    /// </summary>
    public void DisconnectWithMessage(string message)
    {
        if (_transport.IsClosed)
            return;

        Protocol.Login.SendDisconnect(message);
        _transport.FlushOutgoing();
        _transport.Disconnect();
    }

    /// <summary>
    /// Flush pending game packets then close transport — used after PlayStatus reject (§43).
    /// </summary>
    public void FlushAndDisconnect()
    {
        if (_transport.IsClosed)
            return;

        _transport.FlushOutgoing();
        _transport.Disconnect();
    }

    /// <summary>
    /// Called by <see cref="GameSessionHost"/> on the network thread when the transport session ends (client disconnect, kick or
    /// timeout): stops the world stream, takes the player out of the online registry and hands the closed connection to the loop.
    /// </summary>
    public void HandleClose(GameTransportCloseReason reason)
    {
        Context.Logger.Info($"Session closed ({reason}): {_transport.EndPoint}");
        StopWorldStreamWorker();

        if (Player is not null)
        {
            // The network thread owns transport teardown only. The game loop decides what the departure means for the world:
            // DepartureSystem announces it and clears the player's place, InventorySystem releases containers and saves,
            // PresenceSystem publishes the facts (ADR §183).
            Context.PlayerManager.Remove(Player);
            Context.PlayerManager.SubmitClosedConnection(new ClosedConnection(Player, ToLeaveReason(reason)));
        }

        _transport.HasGameIdentity = false;
    }

    private static PlayerLeaveReason ToLeaveReason(GameTransportCloseReason reason) => reason switch
    {
        GameTransportCloseReason.Timeout => PlayerLeaveReason.TimedOut,
        GameTransportCloseReason.ServerDisconnect => PlayerLeaveReason.Removed,
        _ => PlayerLeaveReason.Disconnected
    };

    /// <summary>
    /// Chamado pelo <see cref="GameSessionHost"/> sempre que chega um
    /// datagrama de game packet pra essa sessão. Cuida da descompressão e distribui cada
    /// data packet contido pro handler ativo.
    /// </summary>
    public bool HandleGamePacket(ref BinaryStream stream)
    {
        if (IsClosed)
        {
            stream.Dispose();
            return false;
        }
        var compressionType = stream.PeekByte();

        switch (compressionType)
        {
            case PacketCompression.ZLIB or PacketCompression.SNAPPY or PacketCompression.NONE:
                stream.ReadByte();
                break;
            default:
                compressionType = PacketCompression.NOT_PRESENT;
                break;
        }

        byte[]? pooledDecompressed = null;
        try
        {
            if (compressionType == PacketCompression.ZLIB)
            {
                // MemoryStream direto sobre o array existente (com offset), sem copiar o
                // conteúdo restante pra um array novo só pra alimentar o DeflateStream.
                using var memoryStream = new MemoryStream(stream.Buffer, stream.Offset, stream.Length - stream.Offset, writable: false);
                using var inflater = new DeflateStream(memoryStream, CompressionMode.Decompress);

                var decompressed = InflateToPooledBuffer(inflater, out var decompressedLength);
                stream.Dispose();

                pooledDecompressed = decompressed;
                stream = new BinaryStream(decompressed, decompressedLength);
            }

            if (compressionType == PacketCompression.SNAPPY)
            {
                // The server only ever advertises ZLIB in NetworkSettingsPacket (LoginSessionHandler),
                // so a compliant client never sends this prefix. Rejecting it explicitly avoids
                // silently parsing still-compressed bytes as plaintext packet data.
                throw new NotSupportedException("Snappy-compressed game packet received, but Snappy decompression is not implemented.");
            }

            // Inbound batch framing (Phase XXVII): each subpacket used to be copied into its own
            // byte[] (GamePacket.Decode) purely so it could be handed to a handler that immediately
            // wrapped it in a fresh BinaryStream and consumed it synchronously — no ownership ever
            // needed to survive past that call. ReadSubstream gives the same synchronous, bounded
            // access over the SAME backing buffer (the decompressed pooled array, or the original
            // frame buffer when uncompressed) with no per-subpacket allocation. The length prefix is
            // client-controlled; ReadSubstream itself rejects a declared length exceeding what's
            // actually left in the batch before creating the window, so a malformed length cannot
            // read into whatever follows.
            while (!IsClosed && !stream.IsEndOfFile)
            {
                var length = stream.ReadUnsignedVarInt();
                var subpacket = stream.ReadSubstream(length);
                HandleDataPacket(ref subpacket);
            }

            return false;
        }
        catch (Exception exception)
        {
            // A batch that cannot be decompressed or framed is the client's fault, not the transport's (ADR §183).
            Context.Logger.Warning(
                $"Inbound batch from {Player?.Username ?? EndPoint} rejected (handler {_handler.GetType().Name}); disconnecting: {exception.Message}");
            DisconnectWithMessage("Invalid packet.");
            return false;
        }
        finally
        {
            stream.Dispose();
            if (pooledDecompressed is not null)
                ArrayPool<byte>.Shared.Return(pooledDecompressed);
        }
    }

    /// <summary>Limite de segurança contra zip bomb.</summary>
    internal const int MaxDecompressedSize = 2 * 1024 * 1024;

    /// <summary>
    /// Descomprime <paramref name="inflater"/> inteiro pra um buffer alugado do ArrayPool,
    /// crescendo por dobragem quando necessário. Quem chama é responsável por devolver o
    /// buffer retornado ao pool (<see cref="ArrayPool{T}.Return"/>) depois de terminar de
    /// usar o <see cref="BinaryStream"/> que o envolve.
    /// </summary>
    internal static byte[] InflateToPooledBuffer(DeflateStream inflater, out int length, ArrayPool<byte>? pool = null)
    {
        pool ??= ArrayPool<byte>.Shared;
        var buffer = pool.Rent(4096);
        length = 0;

        try
        {
            int read;
            while ((read = inflater.Read(buffer, length, buffer.Length - length)) > 0)
            {
                length += read;
                if (length > MaxDecompressedSize)
                    throw new InvalidOperationException(
                        $"Decompressed data exceeds maximum size ({MaxDecompressedSize} bytes).");
                if (length == buffer.Length)
                {
                    var bigger = pool.Rent(buffer.Length * 2);
                    System.Buffer.BlockCopy(buffer, 0, bigger, 0, length);
                    pool.Return(buffer);
                    buffer = bigger;
                }
            }
            return buffer;
        }
        catch
        {
            pool.Return(buffer);
            throw;
        }
    }

    /// <summary>
    /// The one exception boundary for inbound packets (ADR §183): a packet that fails to decode or to be handled is logged with
    /// its id, the active handler and the player, and the client is disconnected. Handlers do not pick their own catch sets.
    /// </summary>
    private void HandleDataPacket(ref BinaryStream stream)
    {
        Context.Diagnostics.RecordPacketReceived(stream.Length - stream.Offset);

        var header = new DataPacket.HeaderInfo();
        var handler = _handler;
        try
        {
            header.Decode(ref stream);
            DispatchDataPacket(handler, header, ref stream);
        }
        catch (Exception exception)
        {
            Context.Logger.Warning(
                $"Inbound packet {header.Id} from {Player?.Username ?? EndPoint} failed in {handler.GetType().Name}; " +
                $"disconnecting: {exception}");
            DisconnectWithMessage("Invalid packet.");
        }
        finally
        {
            stream.Dispose();
        }
    }

    private void DispatchDataPacket(ISessionHandler handler, DataPacket.HeaderInfo header, ref BinaryStream stream)
    {
        if (header.Id == (int)ProtocolInfo.PACKET_VIOLATION_WARNING_PACKET)
        {
            var warning = DataPacket.From<PacketViolationWarningPacket>(ref stream);
            var packetName = Enum.GetName(typeof(ProtocolInfo), warning.PacketId) ?? "UNKNOWN";
            var context = warning.Context.Replace('\r', ' ').Replace('\n', ' ');
            if (context.Length > 2048)
                context = context[..2048] + "…";
            Context.Logger.Warning(
                $"Client packet violation: packet={warning.PacketId} ({packetName}), type={warning.ViolationType}, " +
                $"severity={warning.Severity}, handler={handler.GetType().Name}, context={context}");
        }
        else if (!handler.HandleDataPacket(this, header, ref stream))
        {
            Context.Logger.Warning($"Unhandled Data Packet: {header.Id} (handler: {handler.GetType().Name})");
        }
    }
}
