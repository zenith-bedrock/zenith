# ADR §223 — One check command, and a test world that is a world

> Part of the [decision log](README.md). Code and docs cite this record as `ADR §223`. Phase 10a of `plans/architecture-2026-12-01.md`.

**Context:** Two things slowed and misled phase 9's work.
- **A stale test assembly ran without anyone noticing.** The loop was `dotnet build` then `dotnet test --no-build`. When the build failed, the tests ran the last good assembly and passed, so a test that did not compile was committed (`adbdffc`, fixed in `308946c`).
- **The test world was empty.** `IntentTestFixture` made no column resident, so every block read as the unknown edge (bedrock). Mob tests about sight, movement and breath relied on that without saying so. ADR §216 surfaced it and added `OpenField` to the tests that broke, which left the default misleading.

**Choice:**
- **`build/check.ps1` and `build/check.sh`** build the solution and stop on a build error before any test runs ("Build failed: no tests were run."). Then they run:
  - the fast loop by default (no Integration or Timing tests, ADR §199);
  - everything with `-Full` / `--full`;
  - a filter with `-Filter` / `--filter`.
  
  `-MaxCpu` / `--max-cpu` caps the build nodes on a loaded machine. `docs/dx.md` points to them.
- **`IntentTestFixture` makes the flat columns within one chunk of the origin resident by default**, so blocks read as the flat terrain.
  - A test that needs fewer passes `residentRadius`: 0 for the origin's column alone, -1 for none.
  - `OpenField` is gone.
  - Two tests now say what they relied on: a fluid arena walled in by the unknown edge (`residentRadius: 0`), and a control packet that loads nothing (the count before and after).

**Why:** A check that can pass on stale code is worse than none. A fixture should be the ordinary case, so the special case is the one a test has to ask for.

**Invariants:**
- A build error makes the script exit non-zero with no test run.
- The suite passes with the resident default. The main test assembly took 21 s with it (2,456 tests), so the nine flat columns per fixture cost little.

**Non-goals:** Splitting the test project by area. The main assembly runs in about 21 s; the build is the slow part on a loaded machine, and splitting would not shorten it.

**Deferred:** None.

**Verification:** `build/check.ps1 -Full`.

**Status (December 2026):** Shipped. `build/check.{ps1,sh}`, `docs/dx.md`, `zenith.Tests/{IntentTestFixture,ChunkRadiusNegotiationTests,EnvironmentFluidFireTests}.cs` and the mob tests that called `OpenField`.
