# Plan 006 — Architecture realignment before the next features

- Status: IN PROGRESS. Step 0 done (ADR §174 to §181, `AGENTS.md` and `docs/decisions.md` corrected). Step 1 done (ADR §182). Step 3 done by diagnosis phase 5 (ADR §188, §189). Step 2 done (ADR §191). Step 4 done (ADR §192). Step 5 done (ADR §193). Plan complete.
- Premise: plan 005 delivered a lot of gameplay (phases A to I, about 15 000 lines between 2026-11-16 and 2026-11-18) and the tests kept up, but it added abstractions **next to** the old paths instead of replacing them. There are now two ways to do most things: two damage pipelines, two effect systems, six item-use paths, two composition roots. Every step below removes one of the two ways. No step adds gameplay.
- Why now: the next roadmap fronts (furnaces, Nether/End, more mobs) each multiply one of these duplications. Doing the consolidation first is cheaper than doing it after.

## Evidence (measured on `f9b06be`)

- **Churn:** the most-edited files since 2026-11-16 are `WorldModule.cs` (16 commits), `ZenithServer.cs` (14), `Blocks.cs` (13), `BlockEditSystem.cs` (13), `World.cs`, `ServerContext.cs`, `MovementSystem.cs` and `ClientPorts.cs` (11 each). A file every feature has to touch is a missing extension point.
- **Size:** `BlockEditSystem.cs` is 764 lines and branches on `Blocks.IsChest` and `Blocks.IsBrewingStand`; `World.cs` is 520 lines.
- **Statics:** `Blocks.Current` (17 `Is*` helpers, 78 `KnownBlock` uses), `EffectTable.Default`, `PotionTable.Default`, `SpawnTable.Default`, `BiomeCatalog.Default`, `FilterRegistry.Default`, `EntityRules.Default`.
- **Parallel pipelines:** `EffectSystem` and `MobEffectSystem`; `BurnSystem`, `FreezeSystem` and `AirSupplySystem` against `MobHazardSystem` (both sides call `SendFreezingEffect`); `PlayerDamage` against `DamageDispatch` plus each species' `TryApplyDamage`.
- **Species:** 11 species systems, 11 `*State` types in `Ecs/`, five registration lines per species in `EntityModule`, hitboxes in a C# `switch`.
- **Composition:** `ZenithServer` and `ServerContext` both build the policy sets, brewing and protect (the `doFireTick` fix had to change both). `ServerServices` has four settable properties (`Projectiles`, `Transients`, `MobEffects`, `MobHazards`) filled by `EntityModule` and read by `WorldModule`, and `s.Brewing ?? CreateDefault(...)` fallbacks.
- **Docs:** `AGENTS.md` listed the ECS as frozen while 51 files use `Zenith.Ecs`. No ADR was written for plan 005 (the last was §173) and `docs/decisions.md` did not change. Plan 005's own "Done" section named classes that do not exist until `f9b06be` fixed it.

## Rules for every step

- The step opens with its ADR (next free number), written before the code, from `docs/adr/TEMPLATE.md`.
- One step is one or more commits of **about 800 lines or less** each. A step that cannot be split that way is two steps.
- No behaviour change unless the step says so: the existing tests pass unchanged, and a test that has to change is called out in the commit message.
- The step is done only when its "done when" holds and the old path is **deleted**, not deprecated.
- Every phase ends as before: full suite green, benchmarks build, this plan updated, local commit.

## Step 0 — Record what exists (DONE)

- ADR §174 (body, attributes, effect table), §175 (filters), §176 (self-named systems and world-state bindings), §177 (environment facade and change policies), §178 (generic block-entity store), §179 (projectile configs and transient actors), §180 (item capabilities), §181 (movement allowance). Each one lists the debt it left, pointing at the step below that removes it.
- `AGENTS.md` no longer lists the ECS as frozen: it names the ADRs that ship it and says players stay outside it.
- `docs/decisions.md`: the ECS non-goal line now matches the shipped species.
- **Open, for the user to decide:** `AGENTS.md` says "commit + push the same day" and `HANDOFF.md` says "never push unless asked". One of the two has to win; until then, local commits pile up.

## Step 1 — One composition root, registries as instances

- **Problem:** two places compose the server; four services are published by mutation halfway through composition; process-wide statics make data impossible to vary per test or per dimension.
- **Do:**
  - One builder (`ServerResources` or similar) creates every shared service and every policy set. `ZenithServer` and the test fixtures (`IntentTestFixture`, `ServerContext` defaults) both call it.
  - `Projectiles`, `Transients`, `MobEffects` and `MobHazards` are created before any module runs and are required constructor parameters of their consumers (no `= null` defaults in `ItemUseSystem`).
  - A `GameData` instance holds the loaded tables (`EffectTable`, `PotionTable`, `SpawnTable`, `BiomeCatalog`, `FilterRegistry`, `EntityRules`, brewing recipes) and is passed in. The `Default` statics become test conveniences over one shared instance, then go away.
  - `Blocks.Current` stays (it is hot-path and everywhere) but gains no new `Is*`: block facts go on `BlockFamily`, decided at catalog load, as `Surface` does since `f9b06be`.
- **Done when:** `ServerContext` builds nothing on its own; `ServerServices` has no setters and no `??` fallbacks; no gameplay code reads a `Default` static.

**Done (ADR §182), with two deviations from the text above:**
- No `GameData` instance. The vanilla tables are immutable data read in about 35 places; they stay process-wide, are now forced and validated at boot by `ServerResources.Load` (stage `gameplay data tables`), and the shared `FilterRegistry` is frozen. So "no gameplay code reads a `Default` static" does not hold, by decision.
- `ServerContext` still creates a `ServerAuthority` and the brewing registry when a test or benchmark passes none; both come from the same builders the server uses, so there is one definition of each.
- Holds as written: `ServerServices` has no setters and no `??` fallbacks (a test reflects over it), the four mid-composition services travel as `EntityModuleOutputs`, and `ItemUseSystem` requires its collaborators.

## Step 2 — One pipeline for living things

- **Problem:** §174 shares the `Body` but not the systems, so every mechanic of a living thing is written twice or only for one side.
- **Do:**
  - A living-body view (`ILivingBody` or a struct handle) over players and mobs with a `BodyComponent`: the body, position, the wire sink for that actor kind, the damage entry.
  - One effect system, one hazard system (fire, freezing, air, sun, rain) and one damage pipeline with BDS-named stages (the `DamageBreakdown` of §174) for both, with species-specific reactions kept as hooks (§173).
  - The player stays outside the ECS (§99, §106).
- **Done when:** `MobEffectSystem` and `MobHazardSystem` are deleted, mob damage returns a `DamageBreakdown`, and a new effect or hazard is written once.

**Done (ADR §191).** `Living` is a struct handle over a player or a mob. One `EffectSystem` and one `HazardSystem` serve both. `DamagePipeline` holds the shared body stages, and `DamageDispatch.Apply` returns the mob's breakdown. `MobEffectSystem`, `MobHazardSystem`, `BurnSystem`, `FreezeSystem` and `AirSupplySystem` are deleted. A mob's hazard counters live in an ECS component.

## Step 3 — Block behaviours, block containers and one item-use dispatch (before the furnace)

- **Problem:** `BlockEditSystem` and the inventory layer branch per block type; item use has six paths, part of them decided on the session thread.
- **Do:**
  - A block-behaviour registry keyed by family, shaped like `RandomTickBehaviors` (the existing precedent): interact, place, break, neighbour change.
  - An `IBlockContainer` contract (open window, validate slot, viewers, drop on break, which entities tick) implemented by chest and brewing stand. `ContainerSessions`, `PlayerWindows`, `InventorySlotResolver` and `StackRequestApplier` stop naming block types. Ticking containers are indexed per column, not found by scanning every column.
  - `InGameUseItemHandler` forwards one raw `UseItemIntent`; `ItemCapabilities` (§180) is the only place that decides what an item does, including block placers (seeds, brewing stand, doors), tilling and fluid holders. No world reads on the session thread.
- **Done when:** `BlockEditSystem` has no `Blocks.Is<SpecificBlock>`; the inventory layer has no chest or brewing-stand branch; the use-item handler has no item names. The furnace is then one behaviour, one container and one data file.

## Step 4 — Level and dimension (before Nether/End)

- **Problem:** `World` holds both level-wide state (`Rules`, `Weather`, `Difficulty`) and per-dimension state (columns, block entities, `Environment`, residency, floor drops).
- **Do:** split them, with an ADR first. A level has one or more dimensions; systems that walk columns take a dimension. Only the overworld exists after this step: no new dimension is added here.
- **Done when:** `World` (or its successor) no longer exposes rules, weather or difficulty, and the dimension ADR for Nether/End can be written against it.

**Done (ADR §192).** `Level` holds the rules, difficulty and weather, and the overworld. `World` is a dimension that knows its level, as BDS's `Dimension::getLevel()` does. `Player.World` is the dimension and `Player.Level` the level. Storage stays with the dimension until the Nether/End ADR.

## Step 5 — Species as data, shared actor spatial index

- **Do:**
  - `RegisterSpecies(system)` replaces the five registration lines per species and checks, at boot, that every `damageSensor` event has a handler (today's check, moved there).
  - `collisionBox { width, height }` in `data/mobs.json` replaces the `MobDefinition.Dimensions` switch.
  - One actor spatial index, rebuilt once per tick next to `PlayerSpatialIndex`, used by projectiles, lightning, potion splash, transient actors and explosions.
  - Potion ids kept as data on the projectile instead of a closure per shot (§179).
- **Done when:** a new mob with existing behaviours is a JSON row and one registration line; no system scans every living mob to find the ones near a point.

**Done (ADR §193).** Collision boxes come from the BDS entities through `pack-tables`, which corrected the golem's height and the cod's width. `RegisterSpecies` is one line per species, with the sensor check at registration. `ActorSpatialIndex` (`stores.Actors`, once per tick) serves every area query. Potions travel as data on the projectile, applied by `PotionImpact`.

## Not in this plan

- New gameplay (furnace, Nether/End, new mobs): each waits for the step that prepares it.
- Behaviour components for mob AI (melee, ranged, flee) as data: worth doing after step 5, when the species shape is stable.
- A vertical movement bound (§181): waits for a real report.
