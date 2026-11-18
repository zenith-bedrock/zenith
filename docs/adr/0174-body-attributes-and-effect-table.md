# ADR §174 — One body model with BDS attributes and a data-driven effect table

> Part of the [decision log](README.md). Code and docs cite this record as `ADR §174`. Written after the fact (plan 005 phase D, `e23f12f`) by plan 006 step 0.

**Context:** Effects were a `switch` per effect inside `EffectSystem`, maximum health was a constant, and mobs had no effects at all. Potions (phase H) needed effects on mobs, Health Boost and Absorption needed a maximum health that changes, and the BDS pack names attributes (`minecraft:health`, `minecraft:movement`, ...) that the movement allowance (§181) wanted to read.

**Choice:**
- `Body` (`Gameplay/Survival/Body.cs`) is the one view of a living thing for the rules: the shared `HealthState`, an `AttributeSet` (`Attributes.cs`) with BDS names whose instances keep a modifier stack (add, then multiply_base, then multiply_total, clamped), and an `EffectSet`.
- `Body.Sync` rebuilds the effect-sourced modifiers (`effect:<name>`) and pushes maximum health and absorption onto the health state.
- `data/effects.json` (`EffectTable`, validated at load: one row per `EffectType`, known attributes, operations and causes) holds every effect's modifiers and periodic or instant rule. `EffectSystem` (players) and `MobEffectSystem` (mobs) both run it.
- A player always has a body (`Player.Body`); a mob gets one the first time something needs it (`EntityRuntime.TryGetBody`, `BodyComponent`).
- Attribute modifiers stay off the wire: like PocketMine (`syncAttributes`) and Dragonfly (`session/player.go`), the final value is sent with an empty modifier list.

**Why:** PocketMine's single `Living` with an `AttributeMap` and `EffectManager` gives mobs effects for free. Copying its class hierarchy would mean moving the player into the ECS, which §99 and §106 kept out, so the shared part is a value (`Body`) instead of a base class.

**Invariants:** `BodyTests` (modifier order, clamping, Health Boost and Absorption); every `EffectType` has exactly one table row, enforced at load.

**Non-goals:** Modifiers on the wire; enchantments and knockback as damage stages (they wait for their features).

**Deferred — known debt:** The body is shared but the **systems are not**. `EffectSystem` and `MobEffectSystem`, the player hazard systems (`BurnSystem`, `FreezeSystem`, `AirSupplySystem`) and `MobHazardSystem`, and `PlayerDamage` and the per-species damage path are still parallel, so a new mechanic is written twice. Plan 006 step 2 removes the duplication.

**Verification:** `BodyTests`, the effect and potion tests. No real-client run.

**Status (November 2026):** Shipped. `Gameplay/Survival/{Body,Attributes,EffectTable,EffectSystem}.cs`, `Gameplay/Entities/MobEffectSystem.cs`, `data/effects.json`.
