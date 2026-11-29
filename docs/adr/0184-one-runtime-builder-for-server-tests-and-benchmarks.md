# ADR §184 — One runtime builder for the server, the tests and the benchmarks

> Part of the [decision log](README.md). Code and docs cite this record as `ADR §184`. Phase 2 of `plans/codebase-diagnosis-2026-11-28.md` (S5).

**Context:** Measured on `39f3071` (diagnosis S5):
- `ZenithServer` composed the server; `IntentTestFixture` built a `ServerContext` with `RecipeRegistry.CreateDefault()`, `CreativeCatalog.CreateDefault()` and no `ServerResources`, no module state store and no event subscriptions; `RuntimeLoadHarness` built its own context and `new InventorySystem(...)` without the container policies production passes. Three compositions, drifting.
- `ServerContext` still constructed things when callers passed nothing: an unused `BlockRegistry`, a second `BucketItems`, `??` fallbacks for brewing, diagnostics and the authority, and the whole `CommandRuntime`.
- The quit → chunk residency release and the presence announcer were subscribed inline in the `ZenithServer` constructor, so no test ever ran them.
- The domain `Player` held a concrete `NetworkSession`, and every test player needed a `RakNetSession` over a `RakNetServer` that opened a UDP socket in its constructor and was never disposed.
- No test covered two players viewing one chest, or breaking a chest another player has open. Both are broken: only the actor is sent the new chest content (`StackRequestApplier`), and breaking a chest clears the other viewers' session without closing their window (`BlockEditSystem.ReleaseBrokenChest`). The brewing stand does both right.

**Choice:**
- `ServerRuntime.Compose` (`Server/Composition/ServerRuntime.cs`) builds everything shared: players, clock, game loop, diagnostics, event bus, entity runtime, the authority (with the world's module state store), the mob spawner, the one `BucketItems`, the command runtime, `ServerServices` and `ServerContext`, and subscribes the lifecycle listeners (presence announcer, residency release on quit). Its inputs are the config, the logger, the world and the loaded `ServerResources`. `ZenithServer`, `IntentTestFixture` and `RuntimeLoadHarness` all call it.
- Registering the systems stays a second step, `GameplayComposition.Register(runtime.Services)`. The server calls it. `GameplayCompositionTests` call it on a composed runtime. The load harness deliberately registers a subset of systems per scenario, because it measures them in isolation; every system it registers is constructed from `runtime.Services`, with the production collaborators (container policies included).
- `ServerContext` is a projection: its constructor only assigns. `BlockRegistry` (never read) is deleted.
- Tests load `ServerResources` once per test process and reuse them; the resources are immutable after load (the creative catalog is frozen).
- The domain `Player` holds only its `IClientChannel`. The session layer reaches a player's `NetworkSession` through an extension member in `Zenith.Session` (`player.Session`), which throws for a player whose channel is not a network session. Gameplay never imports `Zenith.Session`.
- `RakNetServer` opens its socket when it starts, not when it is constructed, so the test doubles open none.
- Chest content changes are sent to every viewer, and breaking a chest closes every viewer's window, as the brewing stand already does. The container contract that removes the per-type branches stays plan 006 step 3 (diagnosis phase 5); these two fixes are what the new tests need.

**Why:**
- A single builder for the shared services is what plan 006 step 1 asked for ("`ZenithServer` and the test fixtures both call it") and did not finish. Forcing the benchmark to register the full system list would change what each scenario measures, so the harness shares the builder, not the list.
- An extension member keeps the session layer's call sites unchanged while the domain type stops depending on the session type. The alternative (an interface on `Player` exposing what the chunk stream needs) would copy most of `NetworkSession` into the domain.
- Binding sockets in a constructor makes every short-lived instance own an OS resource nobody closes; Dragonfly and PocketMine both bind in their start method.

**Invariants:**
- `ServerContext` has no `??`, no `new` of a service and no optional parameter (source test).
- `Zenith.Player.Player` has no member whose type is in `Zenith.Session` (reflection test); no file under `Gameplay/` imports `Zenith.Session` (source test).
- Constructing `RakNetServer` opens no socket (test).
- Two viewers of one chest both see a change; breaking a chest closes every viewer's window; a cross-player chest transfer conserves the item count across chest, players and floor (tests).

**Non-goals:** A DI container; changing the system order; the container contract.

**Deferred:** None.

**Verification:** Full suite and Benchmarks build. New tests: `ChestViewersTests` (a change by one viewer reaches the other; breaking an open chest closes both windows; two viewers taking and one dropping in one tick conserve all ten items across chest, players and floor), `RuntimeCompositionTests` (context is a projection; the player has no session-layer member; gameplay does not import the session layer; a test fixture runs the server's quit listener), `OutputBacklogBudgetTests.Constructing_a_server_opens_no_socket`. Changed tests: `GameplayCompositionTests` register the gameplay systems on a composed runtime; `SessionHygieneTests` use a server that sends nothing (they used to send real datagrams from an unstarted server); three tests build a player with `connection:` instead of `session:`. `zenith.Tests` went from about 5 minutes to about 1 minute: the fixture no longer parses the catalogs per test and opens no socket. No real-client run.

**Status (November 2026):** Shipped. `Server/Composition/ServerRuntime.cs`, `Server/{ServerContext,ZenithServer}.cs`, `Server/Composition/{GameplayComposition,WorldModule,PlayerInputModule}.cs`, `Player/Player.cs`, `Session/PlayerSession.cs`, `Gameplay/Inventory/{HeldActionSystem,StackRequestApplier}.cs`, `Gameplay/WorldInteraction/BlockEditSystem.cs`, `src/raknet/RakNetServer.cs`, `src/zenith.Tests/IntentTestFixture.cs`, `src/zenith.Benchmarks/RuntimeLoadHarness.cs`.
