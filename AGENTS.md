# Zenith — agent guide

**Philosophy:** who decides ≠ who transmits ≠ who serializes. Read [`ARCHITECTURE.md`](ARCHITECTURE.md) before changing layers.

## Where code lives (`src/zenith/`)

| Folder | Role |
|--------|------|
| `Gameplay/` | Decide + GameLoop / systems |
| `World/` | Terrain, Dimension, Blocks, palettes, chests, floor drops |
| `Geometry/` | AABB / spatial math pura (sem World/Player) |
| `Player/` | Player, intents, inventory, manager |
| `Server/` | Boot, config, identity, context |
| `Packets/` | Wire models — **serialize only** (no Server/World/Player) |
| `Protocol/` | Transmit already-decided outcomes (`*Protocol`, ColumnSend, ProtocolGate) |
| `Session/` | Inbound SM — handlers, NetworkSession, PlayerVisibility |
| `Network/` | Transport boundary only — `IGameTransport*`, `GameSessionHost`, RakNet/NetherNet adapters, `GameTransportFactory` (§143) |
| `Event/` `Log/` `data/` | Infra / embedded assets |

`Network/` is the transport boundary, **not** a catch-all: sessions/handlers/gameplay never reference a concrete transport, only `IGameTransportConnection`. Leaf libs (`libs/nbt`, `libs/leveldb`, `libs/binary`, `libs/logging`, `src/raknet`, `src/nethernet`) stay separate and never reference `zenith`.

**Single-writer gameplay ownership:** authoritative `Player`/`World`/inventory/combat state is
normally written only by its owning gameplay execution context (currently the GameLoop). Network
and async work publish bounded immutable intents/results; locks belong at those handoff boundaries,
not as permission for shared domain writers. This does not prohibit concurrent I/O, networking,
compression, storage, caches, metrics, or session infrastructure. Never hold a lock across await,
I/O, protocol send, or external callback.

**Correctness-critical state:** do not claim “anti-dup” generically. Define and test the concrete
invariant: duplicate/stale/failed/cancelled input must not create extra authoritative state or
leave a partial commit. Use generation/request IDs/snapshots only where a real transition needs
them; for resource movement, test conservation across all participating stores.

## Rules & docs

- Always-on: [`.cursor/rules/zenith-architecture.mdc`](.cursor/rules/zenith-architecture.mdc), [`.cursor/rules/folder-layout.mdc`](.cursor/rules/folder-layout.mdc), [`.cursor/rules/naming.mdc`](.cursor/rules/naming.mdc)
- Intent/tick, raknet, testing: other files under `.cursor/rules/`
- **Agent skills (invoke explicitly):** `zenith-post-impl-audit` — audit git status/diff vs architecture/DX after implementation; `zenith-unit-tests` — add leaf unit tests when the diff warrants them. One copy, under [`.claude/skills/`](.claude/skills/) (Claude Code, Cursor and OpenCode all read it)
- Decisions: [`docs/adr/`](docs/adr/README.md) — one file per ADR (`ADR §N` = `docs/adr/NNNN-*.md`); write the ADR **before** a new layer/abstraction, from [`TEMPLATE.md`](docs/adr/TEMPLATE.md). [`docs/decisions.md`](docs/decisions.md) holds the timeline and the explicit non-goals
- **Technical references:** [`docs/technical-reference.md`](docs/technical-reference.md) — protocol SSOT, ADR § index, external study repos (PM/DF/Endstone/Mojang), what is owned vs borrowed
- Roadmap: [`docs/roadmap.md`](docs/roadmap.md) — H1 closed; pick from **Yes-next** (no PM parity chase)
- Refs habit: [`docs/dx.md`](docs/dx.md) — Dragonfly essentials + PocketMine issues as footgun catalog (not plugin/command framework copy)
- DX: [`docs/dx.md`](docs/dx.md) — includes how to use Mojang `bedrock-protocol-docs` (`r/26_u4`) as a historical **2169** reference vs Zenith's current stable target **2225 / Bedrock 1.26.62** (the 2193 → 2225 wire review is in `docs/protocol-churn.md`); ADR §79's original migration ledger is historical and later closures are recorded under §82–§93
- Naming: [`docs/naming.md`](docs/naming.md) — verb prefixes (`Handle`/`Apply`/`Try`/`Send`/`Relay`…); **no `Maybe*`**
- Platform health (not H1 product): [`docs/robustness-dx-debt.md`](docs/robustness-dx-debt.md) + ADR §54 — includes **critical delivery risks** (dirty&gt;remote, store SoftCap, leaf CI vs Bedrock E2E)
- Protocol smoke bot (ADR §58): [`zenith-bedrock/zenith-smoke-bot`](https://github.com/zenith-bedrock/zenith-smoke-bot) — Bun + bedrock-protocol; **not** inside this C# repo
- **Delivery:** if you close an audit/hygiene gap, **commit it locally the same day**: a dirty working tree is a process failure, not WIP. Pushing is the maintainer's call: push only when asked.

Frozen: Scheduler, VisibilitySystem, DI and plugin API — unless a concrete feature forces them (record in decisions first). The ECS (`Zenith.Ecs`) is **not** frozen: it ships for mobs, projectiles and transient actors (ADR §106, §107, §132, §173, §179); players stay outside it and share rules with mobs through `Body` (ADR §174). Grow it only through those records. Current consolidation work and its order: [`plans/006-architecture-realignment.md`](plans/006-architecture-realignment.md). `/` commands are an allowed product/DX surface: grow them from concrete gameplay commands. Their core is protocol-independent (definitions, parse/validation, permissions, aliases and feedback); Bedrock adapts definitions to client metadata/autocomplete only. Commands never own gameplay state, and plugin-facing command hooks/discovery remain deferred until the plugin API has a real domain boundary.

## Before implementing a new gameplay feature (ADR §97)

`IGameSystem` is a tool, not a mandatory boundary. Do not default to "gameplay feature → create a System" or "discrete action → create a Command + Handler + Event" without justification — both are equally rigid, just with different names. Read [`docs/adr/0097-runtime-execution-model.md`](docs/adr/0097-runtime-execution-model.md) before choosing a mechanism, and answer these internally first:

1. What triggers this behavior?
2. Who owns the authoritative state?
3. Does it require tick execution (continuous evaluation, ordering against other gameplay this tick)?
4. Does ordering against other gameplay matter?
5. Does it need temporary/pending state — or can it call a runtime API directly? A handler may answer its own client directly when no authoritative state is read or written (`RequestAbility` refreshing the sender's abilities, ADR §97). Anything that reads the inventory or the world, or fans out to peers, is decided on the game loop (ADR §183; the selected hotbar slot moved there because it depends on a claim only the loop can check).
6. Does it need cross-thread synchronization — and is that concurrency inherent to the problem (real-time network arrival, async I/O) or created by the mechanism you're about to add?
7. Can it execute directly inside the gameplay runtime, synchronously, from the handler?
8. Is a new abstraction (Command/Event/Scheduler/Dispatcher) justified by ≥2 real, current use cases — not a hypothetical future one?
9. How will this be tested — does it need a substitutable seam, or does a direct test of the method already suffice?
10. How does the closest reference implementation (PocketMine/Dragonfly/Minestom/Cuberite) handle this behavior, and is that technique applicable, partially applicable, or inadequate given Zenith's constraints (single-thread tick, C#, no ECS)?

Do not create an `IGameSystem` merely to move work out of a packet handler. Preserving the gameplay/network boundary does not imply deferring every operation to the next tick. Prefer the simplest execution model that preserves authority, ordering, thread ownership, and testability.
