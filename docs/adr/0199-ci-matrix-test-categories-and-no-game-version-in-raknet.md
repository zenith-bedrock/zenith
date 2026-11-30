# ADR §199 — CI on Linux and Windows, test categories, no game version in RakNet

> Part of the [decision log](README.md). Code and docs cite this record as `ADR §199`. Phase 8e of `plans/codebase-diagnosis-2026-11-28.md` (S13).

**Context:** Measured at `cdebdf5`.
- **CI** was one Ubuntu job with no NuGet cache and no hang timeout. Development happens on Windows, and `RakNetServer` has a Windows-only socket path.
- **Serial builds.** CI and the release workflow built and tested one project at a time (`-m:1 -p:BuildInParallel=false`). Commit `59d237b` added that to calm a wall-clock terrain gate.
- **No categories.** No test carried a `[Trait]`, so the socket and wall-clock tests could not be left out of an inner loop.
- **Game version in the transport.** The RakNet leaf library defaulted its MOTD to `ProtocolVersion = 2193` and `"1.26.52"`, a game version three releases old, inside a library that must not know the game.

**Choice:**
- **CI runs on `ubuntu-latest` and `windows-latest`.**
  - It takes its SDK from `global.json` and caches `~/.nuget/packages`, keyed by the package and project files.
  - It runs the whole suite with `--blame-hang-timeout 5m`, which also collects a dump.
  - It builds in parallel; the release workflow does the same.
- **Two categories.** Tests that bind real sockets or run a server carry `[Trait("Category", "Integration")]`: the server lifecycle, the NetherNet transport, the RakNet server lifetime and the Axolotl LAN and integration tests. Tests that wait on real wall-clock time carry `[Trait("Category", "Timing")]`: the precise waiter and the leveldb torn-read test. `docs/dx.md` gives the fast loop that leaves both out. CI and the pre-commit run still run everything.
- **RakNet's MOTD version has no default.** `ProtocolVersion` defaults to 0 and `VersionName` to `""`, and the host sets them; Zenith sets them from `ServerIdentity`.

**Why:**
- **Parallel builds.** The serial build hid load sensitivity instead of removing it. The tests it protected now measure work or use fixed seeds (the flood budget, fire seeds, chunk-stream pacing, the leveldb barrier), so parallel runs are safe. The full suite passed in parallel on every run in this series.
- **Hang timeout.** A hung test should fail with a dump rather than burn the job's whole timeout.
- **Windows.** A Windows-only socket path tested only on Linux is untested.

**Invariants:**
- The workflow file itself: the matrix, the cache and the hang timeout.
- The categories are attributes on the tests.
- The RakNet sources contain no game version.

None of these has a test of its own; the workflow runs on every push.

**Non-goals:**
- Moving the 284 test files into folders that mirror `src/zenith`, a rename of every file with no behaviour change.
- The duplicated infrastructure S13 lists: two token buckets, a second logger in NetherNet, hand-written NBT in a tool, and a hand wire encoder in a probe tool. Each is its own change.

**Deferred:** None.

**Verification:** Full suite, run locally in parallel; the fast-loop filter ran green. The workflow is checked by its first run on GitHub, which this change cannot do from here.

**Status (November 2026):** Shipped. `.github/workflows/{ci,release}.yml`, `src/raknet/RakNetServer.cs`, the categorized tests, `docs/{dx,alpha-gate}.md`.
