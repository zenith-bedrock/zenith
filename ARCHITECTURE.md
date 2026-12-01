# Zenith architecture

One line: **who decides ≠ who transmits ≠ who serializes.**

This is the one architecture document: the constraints you work under and the shape of the code. The reasons live in the
decision records ([`docs/adr/`](docs/adr/README.md); `ADR §N` is `docs/adr/NNNN-*.md`). Narrative docs (comparisons, DX,
history) live in [`docs/`](docs/README.md).

## Roles

| Role | Responsibility |
|------|----------------|
| **Gameplay** | Decides: world, inventory, entities, rules. Owns the runtime (`GameLoop`, systems). |
| **Handler** | Inbound session state machine. Decodes, validates (NaN/Infinity, bounds), records intent or calls a runtime API. |
| **Protocol** | Turns already-decided outcomes into packets and sends them. Does not choose visibility or chunk sets. |
| **Packets** | Bedrock wire models: encode/decode only. |
| **Transports** | RakNet or NetherNet carry Bedrock batches. The session sees only `IGameTransportConnection` (ADR §143). |

Orchestration: handlers drive the connection; the `GameLoop` drives the tick. Type dependencies point one way, downward. Lower layers never know upper ones.

## Layout

```
libs/
  nbt/          Zenith.Nbt: NBT (LE, Network, BigEndian); no reference to zenith or the transports
  leveldb/      Zenith.LevelDB (ZLDB): Zenith's own paged LSM key-value store (ADR §168)
  binary/       BinaryStream
  logging/ diagnostics/
src/
  raknet/       RakNet transport; knows no game version (ADR §199)
  nethernet/    Zenith.NetherNet: WebRTC, signaling, framing; no reference to zenith (ADR §140, §143)
  zenith.PacketGenerator/  source generator for [GamePacket] packets
  zenith/
    Gameplay/
      Runtime/          GameLoop, GameClock, IGameSystem, TickSchedule, PreciseWaiter
      Ports/            ClientPorts (IClientChannel and its feature channels), ClientVocabulary (MobKind, WindowKind, ArmSwing, ...)
      Commands/         CommandCatalog, CommandRuntime, selectors
      Entities/         species systems (ZombieSystem, CowSystem, ...), MobCore, DamageDispatch, ActorReplication,
                        ActorSpatialIndex, ProjectileSystem, TransientActorSystem, MobSpawner
      Survival/         Body, Living, DamagePipeline, EffectSystem, HazardSystem, HungerSystem, MovementSystem, PlayerDamage, ...
      WorldInteraction/ BlockDigSystem, BlockEditSystem, GravitySystem, BlockUpdateSystem, RandomTickSystem,
                        ChunkResidencySystem, FloorDropSystem, Explosion, Fire/, Fluids/
      Inventory/        InventorySystem, StackRequestApplier, ContainerSessions, Containers/, Furnace/, RecipeRegistry,
                        CreativeCatalog, EquipmentSystem, ItemUseSystem
      Replication/      cross-domain fan-out (BlockCrackFanout, ChestLidFanout, ArmorFanout, ...), PlayerVisibility,
                        ChatSystem, GameModeSystem, TimeSyncSystem, WeatherSystem, PlayerPresenceAnnouncer
      Permissions/ Policy/ Filters/ Loot/ Modules/
    Ecs/          EntityRuntime, components, per-species state
    World/        Level, World (one dimension), Dimension, WorldColumn/Section, Blocks, palettes, stores, storage, Noise/
    Player/       Player and its components, intents, inventory, PlayerManager
    Rulebook/     game rules and difficulty
    Geometry/     Aabb and pure spatial math (no World/Player)
    Modules/      internal server modules (Protect)
    Reference/    captured BDS reference bytes (depends on nothing else in the server)
    Server/       ZenithServer, ServerContext, ServerConfig, ServerIdentity; Composition/ (resources, runtime, modules)
    Event/ Log/
    Packets/      DataPacket, IEncodable/IDecodable, ProtocolInfo; no Server/World/Player/Gameplay
    Protocol/     *Protocol (implement the client ports), JoinPackets, ColumnSend, ProtocolGate
    Session/      NetworkSession, Handler/, JoinSequence/JoinSystem, ChunkStreamSystem, PeerRelay, BedrockCommandAdapter,
                  login and Franchise key validation
    Network/      transport boundary only: IGameTransport*, GameSessionHost, RakNet/NetherNet adapters, GameTransportFactory
    data/         embedded vanilla data (palettes, recipes, mobs.json, loot, spawns, join data, manifest)
```

Folders are roles. `Network/` is the transport boundary (ADR §143), not a catch-all: sessions, handlers and gameplay never
name a concrete transport.

`Gameplay/` is organized by domain, not by execution mechanism. `IGameSystem` is an execution model, not a boundary, so there
is no flat `Systems/` folder. Put code where its domain says. Do not create `Common/`, `Utils/`, `Helpers/`, `Misc/`, `Core/`,
`Managers/`, `Shared/`, `Infrastructure/` or `Services/` inside `Gameplay/`.

## Flows

### Outbound

```
Gameplay → IClientChannel (ports) ⇢ *Protocol → Packets (IEncodable) → compression → session → transport
```

Gameplay never names a session, a protocol class or a packet. It talks to a client through the ports in
`Gameplay/Ports/ClientPorts.cs`: `IClientChannel` and its `IEntityChannel`, `IInventoryChannel`, `IWorldChannel`,
`IChatChannel` and `IUiChannel`, for example `player.Client.Entity.SendAddMob(MobKind.Zombie, ...)`. The ports belong to
gameplay; the `*Protocol` classes implement them, and `NetworkSession` is the `IClientChannel` (ADR §184).

- **Ports speak the domain** (ADR §196): `bool onGround`, `WindowKind`, `ArmSwing`, `EffectType`. The protocol maps them to
  flag bytes, window types, swing strings and effect ids. Window ids stay on the port: gameplay allocates one per open.
- Port methods say what happened ("this mob appeared"), not how the wire says it.
- `Player.Client` is the session by default; `Player.AttachClient` swaps in a test double or a scripted client.
- Gameplay gets its dependencies from its owner, not the session: `player.World`, `player.Level`, `player.ItemPalette`,
  constructor-injected services.
- Transport orchestration lives in `Session/`, not `Gameplay/`: `ChunkStreamSystem` (streaming and the spawn-ready barrier),
  `JoinSystem`, `PeerRelaySystem` (skin and emote relays).

`ArchitectureBoundaryTests` enforces this on the compiled IL and the sources: packets reference no domain or protocol layer;
gameplay references neither `Zenith.Packets`, `Zenith.Session` nor `Zenith.Protocol`.

### Inbound

```
transport receive callback
  → Handler (decode, validate)
  → pending intent (e.g. MovementInputState, PlayerIntents, PlayerDig) — intent only
  → GameLoop tick
  → System (MovementSystem, BlockDigSystem, BlockEditSystem, InventorySystem, ...)
  → ports → Protocol → transport
```

The network thread decodes; the loop decides (ADR §183). The network thread never mutates authoritative gameplay state (final
position, inventory, world). Anything that reads the inventory or the world, or fans out to peers, is decided on the loop.

### Join

`JoinSequence` is the one description of what a joining client is sent, in BDS's order, stage by stage (ADR §190). The world
entry and the spawn release run on the loop (`JoinSystem`); the resource-pack handler only records that the client finished.
Packets that are immutable after boot (item registry, creative content, crafting data, biomes, ...) are encoded once into
`JoinPackets` by `ServerResources` and sent as bytes. Deliberate differences from BDS are listed as data next to the sequence.
`JoinSequenceGoldenTests` compares the order and counts with the BDS capture.

### Packets

A packet declares what it can do (ADR §194). `IEncodable` is what can be sent; `IDecodable` is what can be read. `DataPacket`
holds only the id and header; it has neither. The send paths take `IEncodable` and the decode paths require `IDecodable`, so
sending an undecodable packet or decoding a send-only one does not compile. `PacketCapabilityTests` pins the rest.

## Ownership

### Single writer

Authoritative gameplay state normally has **one writer**: its gameplay execution context, today the `GameLoop`. Network and
async workers produce immutable messages; they publish inputs or results into bounded handoffs, and the tick revalidates and
applies them. Async I/O follows the same rule: no continuation regains authority after `await`; it publishes a result for the
owner to apply.

Single-writer ownership is not a single-threaded server. I/O, compression, networking, storage, caches and metrics run
concurrently. Locks and atomics are fine for queues, sessions, storage, caches and metrics. They must not turn composite domain
fields into multi-writer state. Never hold a lock across `await`, I/O, a protocol send or an external callback.

Before adding a handoff to the loop, show that the result must read or mutate authoritative state or take part in
deterministic gameplay ordering. Before allowing a mutation outside the owner, show that it is not authoritative state, or
record a concrete exception. Do not create intents or queues for logging, metrics, storage, connection, cache or compression
by reflex. `ArchitectureBoundaryTests.Player_state_is_written_only_by_its_owners` pins who may write each `Player` scalar.

### Correctness-critical transitions

Do not call a subsystem "anti-dup" in general. For valuable authoritative state, define and test the concrete property:

- client input does not create an item by itself;
- an accepted request commits once;
- a failure or rejection preserves the state;
- stale requests, sessions and results do not apply;
- a replay creates no new state;
- cancellation or disconnect leaves no partial commit.

For an operation that moves resources, test conservation across every participant. Add generation, request-id or snapshot
guards only where that risk is real.

## Rules

1. **Protocol transmits; it does not decide.** It does not choose chunks, visibility or inventory outcomes.
2. **Protocol holds no gameplay state.** Only its session and send infrastructure.
3. **Gameplay never references `Zenith.Packets`** (`DataPacket`, `ProtocolInfo`), `Zenith.Protocol` or `Zenith.Session`.
4. **Packets never know the domain** (`Player`, `World`, inventory, ...). Neither does serialization.
5. **Handlers** decode, validate and record intent, or call a runtime API. They do not change position, inventory or world.
6. **No new abstraction** (`Factory`, `Mapper`, `Dispatcher`, `Builder`, `Scheduler`, `Actor`, ...) without a concrete,
   current limitation. Write the ADR first, from [`docs/adr/TEMPLATE.md`](docs/adr/TEMPLATE.md).
7. While intent ↔ packet is 1:1, a `*Protocol` module may build the packet directly.
8. **Events are loop facts** (ADR §198). `EventBus.Publish` asserts loop ownership; session handlers and `Network/` never
   publish. A failing listener is logged and counted (`EventBus.ListenerFailures`) and the next listener still runs. The bus
   is internal composition, not a plugin surface.

## Choosing an execution model (ADR §97)

`IGameSystem` and the tick are not the mandatory boundary for "anything that is not network". Pick the mechanism from the
feature's behavior. The full heuristic: [`docs/adr/0097-runtime-execution-model.md`](docs/adr/0097-runtime-execution-model.md).

**Strict** (do not trade without an ADR and a concrete forcing feature): transports do not decide gameplay; serialization does
not know the domain; packets are wire only; handlers interpret and call a runtime API, they are not the decision;
authoritative mutation normally has one writer, with explicit, justified exceptions; thread ownership is explicit; no async
continuation regains authority after `await`.

**Flexible** (choose per feature, revisit when it changes): `IGameSystem`, Command, Event, intent/pending state, queue, dirty
flag, scheduler, direct runtime call, dispatcher, service.

Before you implement, answer:

1. What triggers the behavior, and who owns the authoritative state?
2. Does it need tick execution (continuous evaluation, ordering against other gameplay this tick)?
3. Does it need pending state, or can the handler call a runtime API directly?
4. Does it need cross-thread synchronization, and is that concurrency inherent (network arrival, async I/O) or created by the
   mechanism you are about to add?
5. Is a new abstraction justified by at least two real, current use cases?
6. How will it be tested: does it need a seam, or does a direct test of the method suffice?
7. How does the closest reference server (PocketMine, Dragonfly, Minestom, Cuberite) do it, and does that fit Zenith?

- Do not create an `IGameSystem` just to move work out of a packet handler. "Handler does not decide" is not "handler cannot
  call a synchronous runtime API". Example: `RequestAbility` answers only its own client and reads or writes no authoritative
  state, so the handler answers directly. The selected hotbar slot moved to the loop because it depends on a client claim
  only the loop can check (ADR §183).
- Before adding pending state, a queue, a lock, a Command, an Event or a System, name the behavioral need: tick determinism,
  batching, coalescing, ordering between players, rate limiting, reconciliation, transaction semantics, or a real async
  dependency. "Systems run on the tick" is not one.
- Prefer the simplest model that preserves authority, ordering, thread ownership and testability, in that order.

## GameLoop and systems

- `GameLoop` runs at **20 TPS**, advances `GameClock` (tick, world time, measured TPS) and calls systems. It holds no
  gameplay rules.
- Systems implement `IGameSystem` and declare a timing name with `[GameSystem("name")]`. **Registration order is execution
  order.** Each system holds only its own logic.
- The loop is **single-threaded** until a concrete feature forces parallelism.
- The game tick is not the transport tick. RakNet has its own; NetherNet runs on WebRTC callbacks. Both deliver batches to the
  same Bedrock session.
- **Failure is fatal.** A system exception is logged and stops the loop; `ZenithServer` turns it into a coordinated shutdown.
  Accepting packets after a partially applied authoritative transition would hide corruption. Recovery belongs at the boundary
  that knows the operation; there is no generic circuit breaker.
- **Lifetime.** The game loop and the transports share the server's lifetime. When one ends unexpectedly, shutdown cancels
  authority, stops accepting traffic, drains the loops, then settles authoritative state and flushes persistence. `RunAsync`
  is one lifetime per instance (repeat calls return the same task); `ShutdownAsync` is idempotent and returns the same
  operation. A stopped instance is not restarted: create a new one. A critical failure stays observable through `RunAsync`.
- Not on the loop as generic orchestration: packet DI, chat fan-out, session wiring. Systems such as `MovementSystem`,
  `BlockDigSystem` and `BlockEditSystem` mutate domain state on the tick; that is the inbound contract.

### Tick pacing

`Task.Delay` and `Thread.Sleep` are only as exact as the OS timer (about 15.6 ms on Windows), a 30% error on a 50 ms tick.
The loop does not use them for pacing:

- **Own thread.** `RunAsync` runs the loop on a dedicated `zenith-game-loop` thread (above-normal priority, background), so a
  thread pool starved by network work cannot delay a tick.
- **Absolute deadlines** (`TickSchedule`): tick N is due at `start + N * interval`, so a late wake-up does not shift later
  ticks. When behind, ticks run back to back up to `GameLoop.MaxCatchUpTicks` (5); beyond that the lost time is dropped and a
  warning is logged.
- **`PreciseWaiter`**: a cancellable coarse sleep, then a `Stopwatch` spin for the last `SpinMargin` (1.5 ms with a
  high-resolution waitable timer on Windows 10 1803+, 2.5 ms otherwise). Cost: at most the margin of CPU per tick.
- **Metrics** (`ServerRuntimeDiagnostics.Pacing`): `tick.wake-lateness` and `tick.skipped`.
- **Measure** with `dotnet run -c Release --project src/zenith.Benchmarks -- --tick-jitter [seconds]`. The Linux/macOS path
  and the pre-1803 Windows fallback are not measured.

## Composition

### Required resources (ADR §150)

`ServerResources.Load` prepares the data manifest, palettes, block/tool/dig/loot tables, recipes, durability, creative data,
join packets and mob definitions before world storage opens. Each stage reports its name and duration; a failure names the
stage and keeps the cause. Process-wide vanilla tables are immutable once loaded and are forced at boot, so a bad file stops
the boot instead of failing at first use (ADR §182, §185, §186). Preparation never runs a gameplay tick.

To add required data: put parsing and validation with its domain owner, call it explicitly from resource preparation (or from
its composition module when it needs registered systems), pass already-loaded dependencies, and reject invalid references
with the source file and offending entry. Do not hide mandatory I/O behind a gameplay lookup. Boot owns disposable resources
until construction succeeds; on failure it cleans up in reverse order and preserves the original exception.

### Runtime and modules (ADR §182, §184)

`ServerRuntime.Compose` builds everything the server shares, once, for the server, the tests (`IntentTestFixture`) and the
benchmarks (`RuntimeLoadHarness`): players, clock, loop, event bus, entity runtime, authority and policies
(`ServerAuthority.Create`), mob spawner, command runtime, `ServerServices` and `ServerContext`. `ServerServices` has no
settable members.

`GameplayComposition.Register` then runs three modules in order: `PlayerInputModule`, `EntityModule`, `WorldModule`
(`Server/Composition/`). A module builds its systems and registers each with `services.Register(system)`. Each ordering
constraint is written next to its module. What one module builds for another is returned as a value (`EntityModuleOutputs`).
Policy sets freeze when composition ends. `GameplayCompositionTests` pins the full system order, so reordering is a visible
change. To add a system, add it to its module; do not thread a parameter through static helpers.

## Entities and the ECS

A real ECS lives in `src/zenith/Ecs/` (ADR §106, §107, §132, §149). It is authoritative for every actor species in
`MobKind` and `data/mobs.json`: Zombie, Cow, Creeper, Spider, Skeleton, Golem, Enderman, Fish, Bat, Villager and the
Minecart (eleven), plus projectiles and transient actors (lightning, area-effect clouds; ADR §179). All species share
`MobCore`, `DamageDispatch` and `ActorReplication`. A species is data plus one registration: its row in `mobs.json` (health,
families, loot, collision box from the BDS packs) and one `RegisterSpecies` line in `EntityModule` (ADR §193). Area queries go
through the one `ActorSpatialIndex`. See [`docs/ecs.md`](docs/ecs.md) and [`docs/entities.md`](docs/entities.md).

Players stay outside the ECS (ADR §99). Players and mobs share rules through `Body` (ADR §174) and the `Living` handle: one
`DamagePipeline`, one `EffectSystem`, one `HazardSystem` (ADR §191). Sessions, inventory, storage, packets and transport stay
outside the ECS too. Growing it into another domain needs the same evidence as any other new layer.

## Player

`Player` holds identity, client channel, pose, inventory and `Body`. Other state is a component exposed as a property, so a
call site names the responsibility it touches (`player.Dig.BeginBreak(...)`):

| Component | Owns |
|-----------|------|
| `player.Intents` (`PlayerIntents`) | Network-to-tick mailboxes: movement, attack/projectile/eat/interact, block edits, inventory stacks, chat, game mode, respawn, spawn-ready |
| `player.Dig` (`PlayerDig`) | The break in progress and the dig intent queue, behind one lock so the decoder sees a coherent snapshot to authorize a same-packet Predict |
| `player.Windows` (`PlayerWindows`) | The one open container, the 2x2 and 3x3 craft grids, window intents, the ledger of claimed inventory request ids |
| `player.Effects` (`PlayerEffects`) | Active effects (on `Body`) and the pending effect command; `ApplyOrRefreshEffect` is stronger-wins |
| `player.Replicated` (`PlayerReplicatedState`) | What peers were last told (held item, pose, flags), so replication sends only diffs |

Components that need to know whether the player is dead get a `Func<bool>` from `Player`, never `Player` itself.
`Player.TryFinalizeDeath` and `Player.CompleteRespawn` are the only places that reach across components.

### Containers (ADR §188)

`IBlockContainer` is what a player can have open on a block: chest (single and double), crafting table, brewing stand and
`FurnaceContainer` (furnace, blast furnace, smoker). There is one open path and one close path; a close by the client, by
withdrawn access, by death, by disconnect or by the block breaking goes through the same routine. Breaking a container closes
every viewer's window. Window ids are allocated per open (the player inventory keeps window 0). Result slots are take-only.
Stack network ids follow the stack, per session and per slot. `StackId.Empty` is the only empty identity.

## World and persistence

- **`Level` vs `World`** (ADR §192, §301). `Level` holds what is true for the whole save: game rules, difficulty, weather, and its
  dimensions (`Overworld`, `Nether`, `End`). `World` is one dimension: columns of its own height, block entities, residency, floor
  drops, terrain. `Player.World` is the player's dimension; `Player.Level` and `ServerContext.Level` are the level. A world system
  is registered once per dimension and ticked with that dimension's players (`DimensionScopedSystem`); actors live in the
  overworld. Portals move players between dimensions with ChangeDimension (ADR §303).
- **Columns** (ADR §167). A resident `WorldColumn` (24 `Section`s, y −64..319) is the single source of truth; terrain is
  consulted only when a column has no stored copy. Block entities (chests, furnaces, campfires) live inside the column. There
  is no cap on edited cells. `LevelChunk` payloads are built from the live sections and cached by `EditVersion`;
  `ColumnSend.ResyncColumns` re-sends only columns that moved.
- **Terrain** comes from an `ITerrainProvider` on a `Dimension` (ADR §71); `world.terrain` is `flat` (default) or `noise`
  (FastNoiseLite under `World/Noise/`; see [`docs/world-generation.md`](docs/world-generation.md)). Seed and generator mode
  are committed once as world identity and never silently replaced by config (`WorldIdentity.Reconcile`, ADR §108).
- **Storage** (ADR §168). `IChunkStorage` is `ValueTask`-first: `GetAsync`, `PutAsync`, `FlushAsync`, keyed by `RecordKey`
  (a `RecordKind` byte plus payload; column keys sort in world order and carry the dimension as BDS's do, ADR §300). Records: columns, inventory, armor, offhand, player
  data, world metadata, game rules, module state. `WriteBehindStorage` coalesces puts and writes batches; reads see pending
  writes. Columns are written dirty-only, one `ColumnCodec` blob each.
- **ZLDB** (`libs/leveldb`) is Zenith's own format, not Google LevelDB or a Mojang world; only the memtable, block indexes
  and bloom filters stay in RAM. `world.path` empty means `InMemoryChunkStorage`; a failure to open ZLDB never falls back to
  memory silently. Reading Mojang worlds is a separate backend and converter behind `IChunkStorage` (ADR §61). Details:
  [`libs/leveldb/README.md`](libs/leveldb/README.md).
- `FloorDropStore` refuses new cells past its `SoftCap`.
- **NBT**: the block palette `data/block_palette.nbt` is gzip + BigEndian; property data on the wire is Network NBT.

## Blocks and items (ADR §55)

```
A  Wire registry     BlockPalette / ItemPalette (full dump)
B  Stack identity    StackId (Kind = Block | Item, Value): inventory, containers, floor
C  Capability maps   Blocks.TryGetDigProfile, Tools: read from BDS facts (ADR §186); no Item/Block class hierarchy
```

- `World.GetBlock` returns only a block runtime id.
- Survival dig without a dig profile has no authority; do not invent a destroy speed.
- Protocol maps `StackId` to `NetworkItemStack` (item network id, block runtime id, stack network id).
- Recipes match exact `StackId`s.
- Heavy domains (double chest §56, gravity §57/§95, fluids, redstone) get their own ADR and system, not columns in a dig
  profile. Gravity keeps sparse pending cells (`GravityPendingStore`) that fall as a real `falling_block` actor and resolve
  to a block only on landing (ADR §95).
- `Blocks.*` statics are process-wide and immutable after boot; new registries go through the context.
- Glossary and contributor recipe: [`docs/dx.md`](docs/dx.md).

## Config and identity

- **Config** is `zenith.yml` next to the executable (`AppContext.BaseDirectory`), or `{ZENITH_DATA}/zenith.yml` when
  `ZENITH_DATA` is set (one volume, e.g. `/data` in Docker).
- **One immutable config** (ADR §197). `ServerConfig` and its sections are records with `init` properties.
  `ServerConfig.Validated()` is the one place that normalizes and validates, and returns a new config. `ServerConfigLoader`
  loads, applies environment overrides and validates once; `ZenithServer` validates only a config that is not validated yet.
  Nothing writes the config after boot, and there is no runtime reload.
- **Auth**: `auth.accept` lists `xbox`, `self-signed` and `offline`. The server warns at boot when it is not `xbox` only.
  Public exposure requires `accept: [xbox]`.
- **Franchise keys** (ADR §198): one `FranchiseKeyService` (`ServerContext.FranchiseKeys`) owns the `HttpClient`, the key
  cache and the refresh loop. The RakNet login and the NetherNet verifier share it.
- `ServerIdentity.ProductVersion` is the product release; `ServerIdentity.ProtocolVersion`/`VersionName` are the Bedrock
  target. `ProtocolGate` alone decides whether a client protocol is accepted.
- Planned i18n uses `lang/*.toml`, not YAML; operational config stays in `zenith.yml`.

## Commands and chat

`/` commands are an allowed product surface (ADR §100). The core in `Gameplay/Commands/` (`CommandCatalog`, `CommandRuntime`)
is protocol-free: definitions, parsing, permissions, aliases, feedback. `BedrockCommandAdapter` maps it to client metadata and
autocomplete. Chat slash input and `CommandRequest` are recorded as a player intent (at most four waiting), and `CommandSystem` runs
them on the game loop through `CommandRuntime.Execute` (ADR §205), so a command touches loop state only from the loop. Commands own no gameplay state;
mutations go through existing intents or runtime APIs (ADR §97). Grow commands from concrete gameplay needs. Plugin-facing
command hooks and discovery stay deferred.

A command is answered once, as BDS does (ADR §211, ADR §213): `CommandSystem` answers at once what the handler finished (`Applied`,
`Rejected`), with a `CommandOutput` that echoes the request's origin (a chat-typed slash line has none and gets a system message).
A command whose effect happens on a later tick returns `Accepted` and answers nothing; the work it queues carries a `CommandReply`
(caller and origin, as values), and the owner that applies or refuses it answers through `AuthorityGate.Answers`. No command result
is a toast. `/op` and `/deop` change the operator list on the loop (ADR §214): the configured `permissions.operators` plus a
Zenith-owned `zenith-operators.json` in the data directory, merged by `PermissionAuthority`; the target's client is then sent its
abilities and its command list (ADR §215).

Chat goes through `ChatProtocol` with a per-player rate limit (`TokenBucketRateLimiter`) and a maximum length.

## Frozen infrastructure

Do not add for its own sake: Scheduler, Actor model, job system, Service Locator, runtime manager, VisibilitySystem, DI
container, plugin API. Add a layer only when a real feature hits a wall the current design cannot absorb, and record the ADR
first. Gameplay drives the evolution.

- **Future extension** (ADR §21): the first external surface will be `EventBus.Subscribe<T>`, not a public
  `GameLoop.Register` and not hooks on `Protocol.Send*`.
- **Fan-out** to every online player is acceptable at this stage when pose is dirty (ADR §44); tick egress batches per peer.
  Visibility culling is a later product need, not a prerequisite.

## Testing and CI

CI runs the whole suite on `ubuntu-latest` and `windows-latest` with a 5-minute hang timeout (ADR §199). Tests that bind
sockets or run a server carry `[Trait("Category", "Integration")]`; tests that wait on wall-clock time carry
`[Trait("Category", "Timing")]`. The fast inner loop that skips both is in [`docs/dx.md`](docs/dx.md). The architecture rules
above are enforced by tests where possible: `ArchitectureBoundaryTests`, `GameplayCompositionTests`,
`PacketCapabilityTests`, `ClientPortVocabularyTests`, `ServerConfigImmutabilityTests`, `EventAndKeyServiceTests`,
`JoinSequenceGoldenTests`.

## Where to look next

- [`docs/roadmap.md`](docs/roadmap.md): what to work on, by dependency and gate.
- [`plans/`](plans/README.md): active plans, including [`plans/006-architecture-realignment.md`](plans/006-architecture-realignment.md).
- [`docs/adr/README.md`](docs/adr/README.md): every decision and its reason; [`docs/decisions.md`](docs/decisions.md) holds
  the timeline and explicit non-goals.
- [`docs/alpha-gate.md`](docs/alpha-gate.md): the canonical manual smoke checklist with a real client.
