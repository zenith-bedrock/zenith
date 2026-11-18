# ADR §176 — Systems name themselves; world settings are bindings

> Part of the [decision log](README.md). Code and docs cite this record as `ADR §176`. Written after the fact (plan 005 phases A and B, `49115e6`) by plan 006 step 0.

**Context:** A new game system needed an edit in a hand-written timing dictionary as well as its registration, and the two drifted. Game rules, difficulty and weather each had their own send, save and load code (`GameRuleSyncSystem` and its siblings).

**Choice:**
- A game system carries `[GameSystem("name")]` (`GameSystemAttribute`); `ServerServices.Register(system)` reads it, and the diagnostics layout is derived from every class that carries the attribute.
- The order test (`GameplayCompositionTests`) and the single-writer owner table (`ArchitectureBoundaryTests`) stay as deliberate pins.
- `WorldStateBinding` (`Gameplay/Replication/WorldStates.cs`) says how one setting is sent, saved and loaded; `WorldStates.For(world)` lists game rules, difficulty and weather, and `WorldStateSyncSystem` serves every binding. Game rules keep the BDS wire order and their `gr:` storage key, so existing worlds load.

**Why:** Registration and diagnostics now come from one fact, the attribute. A generic binding is justified by three current settings (§97, question 8).

**Invariants:** Every registered system is named, names are unique, and the diagnostics layout equals that set (test). `WorldStatesTests` covers the round trip.

**Non-goals:** A DI container or automatic system discovery; modules still construct and order their systems by hand.

**Deferred:** Command descriptions in the binding and change events per setting wait for a consumer.

**Verification:** `WorldStatesTests`, `GameplayCompositionTests`. No real-client run.

**Status (November 2026):** Shipped. `Gameplay/Runtime/GameSystemAttribute.cs`, `Gameplay/Replication/{WorldStates,WorldStateSyncSystem}.cs`.
