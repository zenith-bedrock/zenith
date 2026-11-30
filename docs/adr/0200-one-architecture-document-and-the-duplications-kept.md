# ADR §200 — One architecture document in English; the duplications Zenith keeps on purpose

> Part of the [decision log](README.md). Code and docs cite this record as `ADR §200`. Phase 8e of `plans/codebase-diagnosis-2026-11-28.md` (S12, S13), closing phase 8.

**Context:** Measured at `aa80484`.
- **Two architecture documents disagreed with each other and with the code.** The root `ARCHITECTURE.md` was in Portuguese and `docs/architecture.md` in English. The disagreements:
  - the ECS coverage ("10 of 12 species");
  - `/` commands, described as out of scope;
  - `ChunkStreamSystem` and `PlayerVisibility` placed in the wrong folders;
  - string storage keys and an in-RAM LevelDB that no longer exist;
  - `ZenithServer` composing services that `ServerRuntime.Compose` builds.
- **S13 listed four duplications:**
  - two token buckets: RakNet's `IpRateLimiter` and Zenith's `TokenBucketRateLimiter`;
  - a second logger interface in NetherNet;
  - hand-written NBT in `bedrock-data`'s palette writer;
  - a hand wire encoder in `tools/cinnabar-terrain-probe`.

**Choice:**
- **The root `ARCHITECTURE.md` is the one architecture document, in English.** It covers:
  - roles, layout, flows, ownership and rules;
  - the execution model, the game loop and composition;
  - entities, the player and the world;
  - blocks and items, config, commands, frozen infrastructure, testing and CI.

  It holds every current constraint from both old files, each checked against the code. Stage notes, the phase-by-phase roadmap and the dated smoke tables are history. They are replaced by "Where to look next", which links `docs/roadmap.md`, `plans/`, the decision log and `docs/alpha-gate.md`. `docs/architecture.md` is a pointer to the root file, and the current guides link the root file directly.
- **The palette writer uses `libs/nbt`.** The tool already referenced it, so its hand-written encoder is gone (commit `aa80484`).
- **Three duplications stay, each for a reason the alternative would break:**
  - **The two token buckets.** They are the same 50 lines with a different key type. The only home both could share is a new leaf library: `raknet` must not reference `zenith`, and Zenith's Protocol layer must not depend on a transport library (`AGENTS.md`, ADR §143). .NET's `System.Threading.RateLimiting` takes no `TimeProvider`, and both buckets' tests run on a fake clock. A shared library for one class costs more than the copy. Each copy has its own tests.
  - **NetherNet's `INetherNetLogger`.** NetherNet is an independent library by decision (ADR §140), and its logger documents that it "stays free of other Zenith packages". Using `libs/logging` would end that independence. Zenith adapts its logger at the boundary (`NetherNetLogAdapter`).
  - **The Cinnabar probe's own encoder.** The probe is an external client that drives the installed Cinnabar core and checks Zenith from outside. An encoder of its own is what lets it catch an encoding bug in the server. Reusing Zenith's packets would make the check agree with whatever the server does.

**Why:** A contributor or an agent reads the architecture document before changing a layer (`AGENTS.md`). Two documents in two languages that each contradicted the code meant the first thing a newcomer read was wrong. Duplication is removed where a shared home already exists, and kept where removing it would break a boundary the decision log already set.

**Invariants:**
- Every ADR the document cites exists, and every relative link and file name in it resolves; this was checked when it was written, by a script in the session.
- `AdrRecordTests` keeps ADR citations resolvable in source.
- There is no test that keeps prose true. The rule (`CONTRIBUTING.md`) is that a change to a layer updates this document.

**Non-goals:**
- Rewriting the dated documents (audits, handoffs, the diagnosis plan's description of the problem). They describe their own time and now link the pointer.
- Moving the test files into folders.

**Deferred:** None.

**Verification:** Full suite and Benchmarks build; `bedrock-data refresh --check` passes for the palette writer change.

**Status (November 2026):** Shipped. `ARCHITECTURE.md`, `docs/architecture.md`, `CONTRIBUTING.md`, `readme.md`, `docs/{README,dx,why-zenith,release-notes-template}.md`.
