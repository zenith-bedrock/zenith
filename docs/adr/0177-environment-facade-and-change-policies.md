# ADR §177 — One environment facade; every environment change asks the policies

> Part of the [decision log](README.md). Code and docs cite this record as `ADR §177`. Written after the fact (plan 002 phase 1, `ee53167`, for the policies; plan 005 phase E, `16b8a5c`, for the facade) by plan 006 step 0.

**Context:** Light, sky exposure, rain and biome climate were read separately by every system that needed them (sun burn, farmland, fire, snow and ice), each with slightly different rules. Separately, the protect module needed to stop explosions, liquids, fire, gravity, growth and decay from changing a region, and those writers had no common gate.

**Choice:**
- `WorldEnvironment` (`World/WorldEnvironment.cs`, `World.Environment`) answers light, sky exposure, biome climate (temperature with the altitude lapse above Y 64, downfall, snow accumulation) and positional precipitation (`PrecipitationAt`, `IsRainingAt`, `IsSnowingAt`, `FreezesWaterAt`, `MeltsColdBlocksAt`).
- `EnvironmentChangePolicies` (`Gameplay/Policy/EnvironmentChangePolicy.cs`) is a list of vetoes, frozen after composition. Every writer without a player behind it asks it per cell with an `EnvironmentCause` (explosion, fluid flow, fire, gravity, support loss, growth, decay, spread). The first denial wins and a throwing policy denies.
- Built-in policy: `FireTickRulePolicy` (the `doFireTick` game rule, `f9b06be`). Module policy: `ProtectEnvironmentPolicy`.

**Why:** One place for climate keeps the five consumers consistent. A veto per cell matches the existing `IBlockEditPolicy` and `IContainerAccessPolicy` seams. A game rule enforced as a policy covers every fire writer (spread, burnout, lava, lightning) with one class instead of a check in each.

**Invariants:** `EnvironmentClimateTests`; `FireTests` covers `doFireTick` off for spread, burnout and lava. A policy registered after `Freeze()` throws.

**Non-goals:** Batch proposals (the unit is the cell); an actor on environment changes.

**Deferred:** The facade hangs off `World`, which also holds level-wide state; it belongs to a dimension (plan 006 step 4). A fire vetoed in place stops being scheduled and does not resume when the veto lifts.

**Verification:** `EnvironmentClimateTests`, `PowderSnowTests`, `FireTests`, the protect tests. No real-client run.

**Status (November 2026):** Shipped. `World/WorldEnvironment.cs`, `Gameplay/Policy/{EnvironmentChangePolicy,FireTickRulePolicy}.cs`.
