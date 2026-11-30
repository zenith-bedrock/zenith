# ADR §198 — Events are loop facts; one Franchise key service

> Part of the [decision log](README.md). Code and docs cite this record as `ADR §198`. Phase 8d of `plans/codebase-diagnosis-2026-11-28.md` (S11), after ADR §197.

**Context:** Measured at `b7f9248`.
- **Events.**
  - `EventBus.Publish` logged a failing listener and went on to the next, with nothing counted. The game loop, by contrast, fails fast.
  - Most events are published on the loop. The exception was `ProtocolNegotiateEvent`, which the login handler published from the network thread. It had no subscriber, and its own documentation called it a footgun: a listener could flip `Accepted` on a protocol Zenith cannot encode.
- **Franchise signing keys.**
  - `FranchiseTokenValidator` held a static `HttpClient` and a static key cache.
  - Two refresh loops fetched into the same cache. `ZenithServer` ran one for the RakNet login. The NetherNet `FranchiseTokenVerifier` ran its own and kept a private copy of the keys.

**Choice:**
- **The protocol gate decides alone.** `ProtocolNegotiateEvent` is removed and the login handler acts on `ProtocolGate`'s outcome. There is no event on the network thread.
- **`Publish` is a loop operation.** It asserts loop ownership (`WorldThread.AssertOwnedByLoop`, as the stack network ids do), and a source test keeps `EventBus.Publish` out of the session handlers and the transport boundary.
- **Listener failures are counted.** `EventBus.ListenerFailures` counts them, each failure is still logged with its event, and the next listener still runs. A listener is an observer: one failing must not stop the others or the tick.
- **`FranchiseKeyService` is the one key source.**
  - It holds one `HttpClient`, created lazily on the first download, so a composed test runtime never opens one. It also holds the cache and the refresh loop.
  - The composition creates it once (`ServerContext.FranchiseKeys`), and the server starts its refresh loop while Xbox logins are accepted.
  - The RakNet login validates against `Fresh()`. The NetherNet verifier receives the same service through `GameTransportEnvironment` and only waits for the first key set.
  - `FranchiseTokenValidator` is now pure validation: token parsing, signatures, claims and key parsing.

**Why:**
- **Counting instead of failing fast.** Failing the tick on an observer's exception would let a cosmetic listener (join messages) stop the world; that is why the bus isolates listeners. Isolation without a count, though, hides a broken listener forever.
- **One key service.** Two refresh loops doubled the requests to Microsoft's endpoint and gave the two transports two views of when keys expire. Statics also made the cache impossible to substitute in a test. Dragonfly and PocketMine keep one authentication key provider per server.

**Invariants:** `EventAndKeyServiceTests`:
- a failing listener is counted and the next one runs;
- no file in `Session/Handler` or `Network` publishes on the bus, and `ProtocolNegotiateEvent` no longer exists;
- one key service downloads once and the NetherNet verifier sees the same set;
- only `FranchiseKeyService` constructs an `HttpClient`, and only `ZenithServer` runs its refresh loop.

**Non-goals:**
- Exposing `ListenerFailures` as a diagnostics metric.
- A plugin-facing event API (ADR §21; `docs/robustness-dx-debt.md` keeps the bus inert).

**Deferred:** None.

**Verification:** Full suite and Benchmarks build. The Franchise validator tests pass unchanged; they already passed keys in explicitly.

**Status (November 2026):** Shipped. `Event/{EventBus,PlayerEvents}.cs`, `Session/{FranchiseKeyService,FranchiseTokenValidator}.cs`, `Session/Handler/LoginSessionHandler.cs`, `Server/{ServerContext,ZenithServer}.cs`, `Server/Composition/ServerRuntime.cs`, `Network/{GameTransportFactory.cs,NetherNet/FranchiseTokenVerifier.cs,NetherNet/NetherNetTransport.cs}`.
