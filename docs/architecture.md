# Architecture

> One-line philosophy: **who decides ≠ who transmits ≠ who serializes.**

This page explains the shape of Zenith. The authoritative constraint list is [`ARCHITECTURE.md`](../ARCHITECTURE.md).

## System map

```
┌─────────────────────────────────────────────────────────────────┐
│ zenith (game server)                                            │
│  Gameplay (decide)  →  Protocols (transmit)  →  Packets (wire)  │
│  Handlers (session SM)     GameLoop / Systems (tick)            │
│  World / Inventory / Player                                     │
└───────────────┬─────────────────────────────┬───────────────────┘
                │                             │
         ┌──────▼──────┐               ┌──────▼──────┐
         │ Zenith.Nbt  │               │Zenith.LevelDB│
         │ LE/Network/ │               │ mem+WAL+SST  │
         │ BigEndian   │               │ c: / ov: keys│
         └─────────────┘               └─────────────┘
                │
         ┌──────▼──────┐
         │   raknet    │  UDP reliable transport (BinaryStream ref struct)
         └─────────────┘
```

Dependency direction is always **down**: gameplay never references `DataPacket`; packets never reference `Player`/`World`; Nbt and LevelDB have **no** references to zenith or raknet.

Folders under `src/zenith/` match roles: `Gameplay/`, `World/`, `Player/`, `Server/`, `Packets/`, `Protocol/`, `Session/` (plus `Event/`, `Log/`, `data/`). Do **not** recreate a `Network/` catch-all — see Layout in [`ARCHITECTURE.md`](../ARCHITECTURE.md) and ADR §48.

## Roles

| Role | Responsibility |
|------|----------------|
| **Gameplay** | Decisions: world, inventory, entities, rules. Owns runtime (`GameLoop`, systems). |
| **Handler** | Connection/inbound state machine. Decodes, validates (NaN/Inf), records **intent only**. |
| **Protocol** | Turns already-decided intents into sends. Does not pick visibility or chunk sets as policy. |
| **Packets** | Bedrock wire models + serialize/deserialize. |
| **RakNet** | Reliable UDP. Separate “network tick” from game tick. |

## Inbound vs outbound

### Outbound

```
Gameplay → IClientChannel (ports) ⇢ Protocol → Packets → (compression) → RakNet
```

Gameplay never names a session, protocol class or packet. It talks to a client through the ports in `Gameplay/Ports/ClientPorts.cs`
(`IClientChannel` and its `IEntityChannel`, `IInventoryChannel`, `IWorldChannel`, `IChatChannel`, `IUiChannel`): `player.Client.Entity.SendAddMob(MobKind.Zombie, ...)`.
The ports belong to gameplay; the `*Protocol` classes implement them (dependency inversion), and `NetworkSession` is the `IClientChannel`.
`ArchitectureBoundaryTests.Gameplay_reaches_the_client_only_through_ports_not_session_or_protocol` enforces it on the compiled IL
(no `Zenith.Session` or `Zenith.Protocol` reference from any `Zenith.Gameplay` type), so it cannot rot.

What follows from that rule:

- Anything that is really transport orchestration lives in the Session layer, not in Gameplay: `ChunkStreamSystem` (spawn-ready
  barrier, wire order channels, handler transitions) and `PeerRelay` (skin and emote relays that read the session's profile).
- Gameplay gets what it needs from its owner, not from the session: `player.Level` (the world), `player.ItemPalette`,
  `World.Logger`, and constructor-injected services such as `BlockEditSystem`'s `ItemDurability`. `player.Session.Context.*` is gone.
- Port methods say what happened ("this mob appeared", "this container opened"), not how the wire says it: one `SendAddMob(MobKind, ...)`
  replaces eleven per-species wrappers, and `SendMobEquipment(id, inventory, slot)` takes the inventory, not a wire item.

Not done (yet): `Player.Client` returns the real session, so a test still needs the session fixture; a recording fake would need an injection
point on `Player`. The ports also still mirror protocol modules one to one; replacing them with events plus one central replication system
is the next step if more decoupling is wanted.

### Inbound (gameplay-affecting)

```
RakNet thread
  → Handler
  → pending intent (e.g. movement / place)
  → GameLoop Tick
  → System (MovementSystem, BlockDigSystem, BlockEditSystem, …)
  → Protocol → RakNet
```

The network thread **must not** mutate authoritative gameplay state (final position, inventory, world). It publishes input; the gameplay owner validates and applies it. Async I/O follows the same rule: it returns a result to the owner, which revalidates it before applying it.

## Composition

### Required resources at startup (ADR §150)

`ServerResources.Load` prepares palettes, block/tool/dig/loot tables, recipes, durability, creative data and mob definitions
before world storage is opened. Each resource stage reports its name and duration; a failure includes the stage and original cause.
Block loot uses the already-loaded item palette. Entity composition loads the spawn table, validates species and population-counter
references, and freezes the spawner before any runtime reader starts. Preparation never executes a gameplay tick.

To add required data: put parsing/validation with its domain owner, call it explicitly from resource preparation (or its composition
module when it needs registered systems), pass already-loaded dependencies, and finalize registration before starting runtime.
Reject invalid references with the source resource and offending entry in the error. Do not hide mandatory I/O behind a gameplay lookup.
Boot owns disposable resources until successful construction; failures attempt reverse-order cleanup and preserve the original exception
(secondary cleanup failures are attached to its `Data`). Successful construction transfers cleanup to server shutdown.
These are internal composition boundaries; plugin discovery, contribution hooks and reload semantics remain undecided.

`ZenithServer` builds the shared objects (world, palettes, stores, the spatial index, the mob spawner) once into a `ServerServices`, then
`GameplayComposition.Register` runs three modules in order: `PlayerInputModule`, `EntityModule`, `WorldModule` (`Server/Composition/`).
A module constructs its systems and registers them with `services.Register(system)`, which pairs the loop with the timing metric the
system's `[GameSystem("name")]` declares. Registration order is execution order, so each ordering constraint is written next to the module that has it,
and `GameplayCompositionTests` pins the full system order: reordering is a visible change in that list.

Adding a system means adding it to its module (or a new module called from `GameplayComposition.Register`), not threading a new
parameter through static helpers. Things several modules share live on `ServerServices`, which has no settable members, and exist
before any module runs. What one module builds for another is returned as a value (`EntityModuleOutputs`) and passed to the other's
constructor. Permissions, policy sets and internal modules come from `ServerAuthority.Create` for the server and the tests alike (ADR §182). (`RuntimeLoadHarness` in the benchmarks still composes its own subset.)

## Player

`Player` holds identity, session/client, pose, inventory and health/vitals. Everything else is a component it exposes as a property, so a
call site says which responsibility it touches (`player.Dig.BeginBreak(...)`, not a flat member among ~140):

| Component | Owns |
|-----------|------|
| `player.Intents` (`PlayerIntents`) | The network-to-tick mailboxes: movement input, attack/projectile/eat/interact, block edits, inventory stacks, chat, game mode, respawn, spawn-ready |
| `player.Dig` (`PlayerDig`) | The break in progress and the dig intent queue; one lock because the decoder needs a coherent snapshot to authorise a same-packet Predict |
| `player.Windows` (`PlayerWindows`) | The open container session, the 2x2 / 3x3 craft grids, window intents, and the bounded ledger of already-claimed inventory request ids |
| `player.Effects` (`PlayerEffects`) | Active status effects (`Active`) and the pending effect command; `ApplyOrRefreshEffect` is stronger-wins |
| `player.Replicated` (`PlayerReplicatedState`) | What peers were last told (held item, pose, flags, last emote tick) so replication systems send only diffs |

Components that need to know whether the player is dead (a dead player accepts no dig, effect, game-mode or non-close window intent; a
respawn intent needs a dead one) receive that as a `Func<bool>` from `Player`, so they never reference it. `Player.TryFinalizeDeath` and
`CompleteRespawn` are the only places that reach across components (abort dig, close the container, drop the respawn intent, forget pose flags).

## GameLoop

- Target **20 TPS**; advances `GameClock`; invokes `IGameSystem` in **registration order**.
- A system exception stops the authoritative loop and starts coordinated server shutdown. Continuing after a partially applied gameplay transition would hide corruption.
- **Single-threaded** until a concrete feature forces parallelism — no Scheduler / Actor / ECS “for cleanliness.”

### Tick pacing

`Task.Delay`/`Thread.Sleep` are only as exact as the OS timer (≈15.6 ms on Windows by default), a 30% error on a 50 ms tick. So the loop does not use them for pacing:

- **Own thread.** `RunAsync` runs the loop on a dedicated `zenith-game-loop` thread (above-normal priority, background), so a thread-pool starved by network work cannot delay a tick. Exceptions are propagated to the awaiting caller unchanged. `GC.GetAllocatedBytesForCurrentThread()` therefore refers to this thread.
- **Absolute deadlines** (`TickSchedule`, pure arithmetic over `Stopwatch` timestamps): tick N is due at `start + N * interval`. A late wake-up never shifts later ticks, so the average rate stays exact. When behind, ticks run back to back up to `MaxCatchUpTicks` (5); beyond that the lost time is given up and a warning is logged, instead of bursting dozens of ticks.
- **`PreciseWaiter`**: a cancellable coarse sleep, then a `Stopwatch` spin for the last `SpinMargin`. Coarse sleep is a per-timer high-resolution waitable timer on Windows 10 1803+ (no machine-wide timer change; margin 1.5 ms), `timeBeginPeriod(1)` + millisecond wait on older Windows (2.5 ms), a millisecond wait on Linux/macOS. Cost: at most the margin of CPU per tick (~0.2–3% of one core at 20 TPS).
- **Metrics** (`ServerRuntimeDiagnostics.Pacing`): `tick.wake-lateness` (timing) and `tick.skipped` (counter).
- **Measuring**: `dotnet run -c Release --project src/zenith.Benchmarks -- --tick-jitter [seconds]` compares the old `Task.Delay` pacing with the current one, the latter on a thread of the loop's own priority. On the Windows 11 dev machine (20 s, 20 TPS, empty tick, 4 runs): old p50 lateness 1.2–9.1 ms, p95 11.6–20 ms, max up to 26.9 ms; new p50 0.001 ms, p99 ≤0.6 ms, max 2–4 ms (the largest are in the first ticks, JIT warm-up). The thread priority matters: the same code on a normal-priority thread showed 2–6 ms stalls in a quarter of the runs (OS preemption even while spinning) and none above 0.3 ms at above-normal; highest priority bought nothing more. The Linux/macOS path and pre-1803 Windows fallback are untested.

Gameplay authority normally has one writer: the `GameLoop`. Networking, storage, compression and logging may run concurrently, but they do not acquire authority over `Player`, `World`, inventory or equivalent gameplay state. Keep synchronization at handoff boundaries; do not hold a lock across I/O, `await`, protocol sends or callbacks.

## Persistence model (world)

| Concern | Approach |
|---------|----------|
| Base terrain | Flat overworld payloads (`ChunkPayloads`), FNV `network_id` hashes |
| Edits | Sparse overlays in LevelDB (`ov:x:y:z`) + in-RAM map; warn-once at overlay/chest thresholds; floor SoftCap refuse (ADR §36); `UpdateBlock` to clients |
| Columns | Optional `c:x:z` — miss não materializa flat (ADR §45); legacy empty ainda migra via Put; `IChunkStorage` is `ValueTask`-first |
| StartGame | `UseBlockNetworkIdHashes = true` so client decodes palette hashes correctly |

We intentionally **do not** rewrite full subchunks on every place/break. Overlay-first matches early-scale needs and keeps PreSpawn simple: `LevelChunk` (base) then overlay `UpdateBlock`s. After spawn, `ChunkStreamSystem` fills the player's view as they move (still flat + overlays).

## Config and identity

- Operational config: `zenith.yml` next to the executable (`AppContext.BaseDirectory`), not cwd or env soup.
- Auth chain signature verification is a **YAML gate** for public exposure — LAN defaults can be softer with a boot warning.

## Frozen infrastructure

Do **not** add for its own sake: Scheduler, Actor model, Job system, Service Locator, Runtime Manager, VisibilitySystem, DI container, or plugin API. Introduce a layer only when a real feature hits a wall the current design cannot absorb.

**ECS is no longer universally frozen.** Since Phase XXI (ADR §106), expanded in Phase XXII (ADR §107), a real ECS exists in `src/zenith/Ecs/`, authoritative for every actor species (the ten mob species, minecart and projectile) — see [`ecs.md`](ecs.md) for what exists and ADR [§106](adr/0106-phase-xxi-accepts-a-real-ecs-for-a-deliberately-small.md), [§107](adr/0107-phase-xxii-expands-the-ecs-roster-and-replaces-the-two.md) and [§149](adr/0149-every-actor-species-is-an-ecs-actor-one-replication.md) for why. Everything else — Player, sessions, inventory, storage, packets, transport — stays under the original freeze: no ECS/generalized runtime there without a concrete feature forcing it, same bar as every other layer in this list.

**Future extension form (ADR §21):** when external extensibility opens, first surface is `EventBus.Subscribe<T>` — not public `GameLoop.Register` and not hooks on `Protocol.Send*`.

Fan-out to all online players is acceptable at this stage when pose is **dirty** (ADR §44); Absolute/UpdateBlock tick egress batches per peer into one GamePacket. Visibility culling is a later product need, not an architectural prerequisite.

## Related

- [Architecture decision records](adr/README.md) — how we arrived here ([timeline and non-goals](decisions.md))
- [ECS runtime](ecs.md) — the Phase XXI ECS design and contracts
- [Entity catalog](entities.md) — current runtime/entity capability catalog
- [Comparison](comparison.md) — how this differs from PocketMine-class stacks
- [`libs/leveldb/README.md`](../libs/leveldb/README.md) — KV internals and backlog
