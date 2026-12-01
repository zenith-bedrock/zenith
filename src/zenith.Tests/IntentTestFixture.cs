using Zenith.Gameplay.Survival;
using Zenith.Gameplay.Permissions;
using System.Collections.Concurrent;
using System.Net;
using Zenith.Event;
using Zenith.Gameplay.Runtime;
using Zenith.Packets;
using Zenith.Player;
using Zenith.Raknet;
using Zenith.Logging;
using Zenith.Binary;
using Zenith.Server;
using Zenith.Server.Composition;
using Zenith.Session;
using Zenith.Session.Handler;
using Zenith.World;
using Xunit;
using Zenith.Gameplay.Inventory;

namespace Zenith.Tests;

file sealed class SilentLogger : ILogger
{
    public void Debug(string message) { }
    public void Info(string message) { }
    public void Warning(string message) { }
    public void Error(string message) { }
}

internal sealed class RecordingRakNetServer : RakNetServer
{
    public ConcurrentQueue<byte[]> Captured { get; } = new();
    public ConcurrentQueue<(IPEndPoint EndPoint, byte[] Datagram)> CapturedByEndpoint { get; } = new();

    public RecordingRakNetServer() : base(port: 0) { }

    public override void Send(IPEndPoint endPoint, ReadOnlySpan<byte> buffer)
    {
        var datagram = buffer.ToArray();
        Captured.Enqueue(datagram);
        CapturedByEndpoint.Enqueue((endPoint, datagram));
    }
}

file sealed class StubSessionHandler : ISessionHandler
{
    public bool HandleDataPacket(NetworkSession session, DataPacket.HeaderInfo header, ref BinaryStream stream) =>
        false;
}

/// <summary>
/// Monta Player + NetworkSession + world sem boot completo do ZenithServer. Shared by ~30 test
/// files (Phase XIII.1) — moved out of IntentContractTests.cs, which is one of its many consumers,
/// not its home; a harness this widely shared needs to be found on its own.
/// </summary>
internal sealed class IntentTestFixture
{
    /// <summary>The server's catalogs, loaded once per test process by the same loader the server uses; immutable after load.</summary>
    private static readonly Lazy<ServerResources> SharedResources = new(() => ServerResources.Load(new RecordingLogger()));

    public PlayerManager Players { get; }
    public World.World World { get; }
    public GameClock Clock { get; }
    public RecordingRakNetServer Transport { get; } = new();
    public ServerContext Context { get; }
    /// <summary>What the server composes, built by the same function (ADR §184). Gameplay systems are not registered: tests tick them.</summary>
    public ServerRuntime Runtime { get; }

    private int _nextPort = 20000;

    /// <param name="config">The server's config; a test that needs other settings passes them here, since a config is immutable (ADR §197).</param>
    /// <param name="residentRadius">
    /// The flat columns within this many chunks of the origin are made resident, so the test world is a world: blocks read as the flat
    /// terrain, and a mob sees and moves across it (ADR §223). A test about the unknown edge passes -1 for none (ADR §216: a column
    /// that is not resident reads as the unknown edge).
    /// </param>
    public IntentTestFixture(ServerConfig? config = null, int residentRadius = 1)
    {
        Blocks.EnsureLoaded();
        Log = new RecordingLogger();
        World = new World.World(new InMemoryChunkStorage(), Log);
        Runtime = ServerRuntime.Compose(config ?? new ServerConfig(), Log, World, SharedResources.Value);
        Players = Runtime.Players;
        Clock = Runtime.Clock;
        Context = Runtime.Context;
        for (var cx = -residentRadius; cx <= residentRadius; cx++)
            for (var cz = -residentRadius; cz <= residentRadius; cz++)
                World.GetOrCreateColumnAsync(cx, cz).AsTask().GetAwaiter().GetResult();
    }

    /// <summary>Everything the server logged for this fixture.</summary>
    public RecordingLogger Log { get; }

    /// <summary>The effect system for players only: no mob lives in this fixture's own runtime (ADR §191).</summary>
    public Zenith.Gameplay.Survival.EffectSystem CreateEffectSystem() =>
        new(new Zenith.Gameplay.Survival.LivingBodies(Players, new Zenith.Ecs.EntityRuntime(), new Zenith.Gameplay.Entities.DamageDispatch()), Context.Gate);

    /// <summary>
    /// The system that carries out a command on the players it names and answers it (ADR §213), reading the queue this fixture's
    /// <see cref="Context"/>.Commands writes to. No mob lives in it.
    /// </summary>
    public Zenith.Gameplay.Entities.EntityCommandSystem CreateEntityCommandSystem()
    {
        var stores = new Zenith.Ecs.EntityRuntime();
        var damage = new Zenith.Gameplay.Entities.DamageDispatch(stores);
        return new(stores, Players, damage, new Zenith.Gameplay.Survival.LivingBodies(Players, stores, damage),
            new Zenith.Gameplay.Entities.MobDirectory(), Runtime.Spawner.Targeted, Context.Gate);
    }

    /// <summary>The hazard system for players only: no mob lives in this fixture's own runtime (ADR §191).</summary>
    public Zenith.Gameplay.Survival.HazardSystem CreateHazardSystem() =>
        new(new Zenith.Gameplay.Survival.LivingBodies(Players, new Zenith.Ecs.EntityRuntime(), new Zenith.Gameplay.Entities.DamageDispatch()), World, Context.ItemPalette);

    public InventorySystem CreateInventorySystem() =>
        new(Players, World, Context.Recipes, Context.Creative, Context.ContainerPolicies);

    /// <summary>
    /// The loop step that checks held-stack claims and resolves use-item requests (ADR §183). A test that sends a packet to a handler
    /// runs it where the server would: after the handler, before the system that consumes what it submits.
    /// </summary>
    public void TickHeldActions() => new HeldActionSystem(World, Context.ItemPalette, Context.Buckets).Tick(Clock, Players.Online);

    /// <summary>The inventory step: window intents, requests and refusals in their FIFO order.</summary>
    public void TickInventory() => CreateInventorySystem().Tick(Clock, Players.Online);

    /// <summary>The handler refused the request: the only thing queued is a refusal for the loop to answer (ADR §183).</summary>
    public static void AssertOnlyRefusalQueued(Player.Player player)
    {
        Assert.True(player.Intents.TryConsumeInventoryStack(out var refused), "a refused request is queued for its reply");
        Assert.NotNull(refused.Refusal);
        Assert.False(player.Intents.TryConsumeInventoryStack(out _));
    }

    public Player.Player AddInGamePlayer(string name, GameMode gameMode = GameMode.Survival) =>
        AddPlayer(name, gameMode, isInGame: true);

    /// <summary>Registered in <see cref="Players"/> but not yet spawned — mirrors the window between
    /// login accept and <c>InGameSessionHandler</c> setting <c>IsInGame</c> (e.g. mid resource-pack).</summary>
    public Player.Player AddPlayer(string name, GameMode gameMode = GameMode.Survival, bool isInGame = false) =>
        AddPlayer(name, gameMode, isInGame, IdentityTrust.Ephemeral);

    private readonly List<Guid> _operators = [];

    /// <summary>An in-game player whose verified identity is listed as an administrator, as a configured operator would be.</summary>
    public Player.Player AddOperator(string name, GameMode gameMode = GameMode.Survival)
    {
        var player = AddPlayer(name, gameMode, isInGame: true, IdentityTrust.Authenticated);
        _operators.Add(player.Uuid);
        Context.Permissions.Replace(PermissionPolicy.Create(
            Context.Permissions.Registry, _operators.Select(id => id.ToString()), null, null, trustSelfAsserted: false));
        return player;
    }

    public Player.Player AddPlayer(string name, GameMode gameMode, bool isInGame, IdentityTrust trust)
    {
        var rak = new RakNetSession
        {
            EndPoint = new IPEndPoint(IPAddress.Loopback, _nextPort++),
            Id = _nextPort,
            Server = Transport,
            MTU = 1400
        };
        var session = new NetworkSession(new Zenith.Network.RakNet.RakNetGameConnection(rak), new StubSessionHandler(), Context);
        var player = new Player.Player(name, session, Players.AllocateRuntimeId(), Guid.NewGuid(), gameMode, level: World, itemPalette: Context.ItemPalette, trust: trust)
        {
            IsInGame = isInGame
        };
        session.Player = player;
        Assert.True(Players.TryAdd(player));
        return player;
    }
}
