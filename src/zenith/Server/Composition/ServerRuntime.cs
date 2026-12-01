using Zenith.Diagnostics;
using Zenith.Ecs;
using Zenith.Event;
using Zenith.Gameplay.Commands;
using Zenith.Gameplay.Entities;
using Zenith.Gameplay.Replication;
using Zenith.Gameplay.Runtime;
using Zenith.Gameplay.Survival;
using Zenith.Gameplay.WorldInteraction.Fluids;
using Zenith.Logging;
using Zenith.Player;

namespace Zenith.Server.Composition;

/// <summary>
/// Everything the server shares, built once by one function for the server, the tests and the benchmarks (ADR §184): the players,
/// clock, game loop, diagnostics, event bus, entity runtime, authority and policies, mob spawner, bucket items, command runtime,
/// <see cref="ServerServices"/> and <see cref="ServerContext"/>, with the lifecycle listeners subscribed. Registering the gameplay
/// systems is the second step, <see cref="RegisterGameplay"/>: the server registers all of them, the load harness a measured subset.
/// </summary>
sealed class ServerRuntime
{
    public required ServerContext Context { get; init; }
    public required ServerServices Services { get; init; }
    public required GameLoop Loop { get; init; }
    public required PlayerManager Players { get; init; }
    public required GameClock Clock { get; init; }
    public required EventBus Events { get; init; }
    public required EntityRuntime Entities { get; init; }
    public required ServerRuntimeDiagnostics Diagnostics { get; init; }
    public required MobSpawner Spawner { get; init; }

    /// <summary>Registers every gameplay system in tick order (ADR §182) and returns the world module shutdown needs.</summary>
    public WorldModule RegisterGameplay() => GameplayComposition.Register(Services);

    /// <param name="diagnostics">The server passes the instance whose lifetime it owns; tests and benchmarks get a fresh one.</param>
    public static ServerRuntime Compose(
        ServerConfig config, ILogger logger, World.World world, ServerResources resources, ServerRuntimeDiagnostics? diagnostics = null)
    {
        diagnostics ??= new ServerRuntimeDiagnostics();
        var players = new PlayerManager();
        var clock = new GameClock();
        var entities = new EntityRuntime();
        var loop = new GameLoop(clock, players, logger, diagnostics.Runtime, diagnostics.Tick, diagnostics.Pacing);
        var events = new EventBus(logger);
        // Permissions, policy sets and internal modules; module state persists with the world (ADR §182).
        var authority = ServerAuthority.Create(config, world, players, logger, new WorldModuleStateStore(world));
        var spawner = new MobSpawner(authority.Gate);
        var buckets = new BucketItems(resources.Items);
        var commands = new CommandRuntime(
            players, authority.Permissions, new DiagnosticsInvestigation(diagnostics.Runtime, diagnostics.Incidents), world.Level.Rules, spawner,
            contributions: [authority.Protect.Command], difficulty: world.Level.Difficulty, weather: world.Level.Weather);

        var services = new ServerServices(
            loop, diagnostics, players, world, resources.Items, resources.Recipes, resources.Durability, resources.Creative,
            entities, new PlayerSpatialIndex(), spawner,
            authority.Gate,
            events,
            authority.BlockPolicies,
            authority.ContainerPolicies,
            authority.EnvironmentPolicies,
            config.World.ChunkResidencySweepIntervalTicks,
            resources.Brewing,
            new MovementAllowancePolicy(config.Movement.EnforceAllowance, config.Movement.StrikesBeforeCorrection, config.Movement.ToleranceMultiplier),
            buckets,
            resources.FurnaceRecipes,
            resources.FurnaceFuels,
            commands);

        var context = new ServerContext(
            logger, players, events, clock, world, config, resources, authority, buckets, commands, diagnostics, new Zenith.Session.FranchiseKeyService());

        SubscribeLifecycle(events, world, context);

        return new ServerRuntime
        {
            Context = context,
            Services = services,
            Loop = loop,
            Players = players,
            Clock = clock,
            Events = events,
            Entities = entities,
            Diagnostics = diagnostics,
            Spawner = spawner
        };
    }

    /// <summary>The internal listeners every runtime has, so tests run the same ones the server does.</summary>
    private static void SubscribeLifecycle(EventBus events, World.World world, ServerContext context)
    {
        // First EventBus domain consumers (ADR §78): join/leave system chat.
        events.Subscribe<PlayerEnteredWorld>(e => PlayerPresenceAnnouncer.OnEntered(context, e));
        events.Subscribe<PlayerLeftWorld>(e => PlayerPresenceAnnouncer.OnLeft(context, e));

        // ADR §114: a departing player's known chunks stop being viewed. Published by the loop's presence step (ADR §183).
        events.Subscribe<PlayerQuitEvent>(e =>
        {
            var known = new List<(int X, int Z)>();
            e.Player.Chunks.CopyKnown(known);
            foreach (var (cx, cz) in known)
                world.ChunkResidency.Release(cx, cz);
        });
    }
}
