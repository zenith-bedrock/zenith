# ADR §182 — One composition root; modules hand their outputs over explicitly

> Part of the [decision log](README.md). Code and docs cite this record as `ADR §182`. Plan 006 step 1.

**Context:** Measured on `cc989e6`:
- `ServerServices` promised that everything several modules share exists before any module runs, yet four of its members (`Projectiles`, `Transients`, `MobEffects`, `MobHazards`) were settable properties filled by `EntityModule` and read by `WorldModule`. `ItemUseSystem` took them as `= null` parameters, so composing the world module without the entity module compiled and silently disabled potions and throwables (`_projectiles?.Launch`).
- `Brewing` and `MovementAllowance` were optional in `ServerServices`, with `?? CreateDefault(...)` fallbacks in the modules.
- The permission authority, the three policy sets and the protect module were built twice: by `ZenithServer` and by `ServerContext`'s defaults (used by every test fixture and the benchmarks). The `doFireTick` fix (`f9b06be`) had to change both.
- The vanilla data tables (`EffectTable`, `PotionTable`, `SpawnTable`, `BiomeCatalog`, `EntityRules`, `MobDefinitions`, the default `FilterRegistry`) are lazy process-wide statics: a malformed file fails at its first use, which for effects is the first effect in play, not at boot. The default `FilterRegistry` was also mutable (`Add` on the shared instance changed every parser's grammar).

**Choice:**
- `EntityModule.Register` returns `EntityModuleOutputs` (projectiles, transient-actor spawner, mob effects, mob hazards). `GameplayComposition.Register` runs the three modules in order and passes those outputs to `WorldModule`'s constructor. `ServerServices` has no settable members, and `Brewing` and `MovementAllowance` are required. `ItemUseSystem` takes its four collaborators as required parameters.
- `ServerAuthority.Create` (`Server/Composition/ServerAuthority.cs`) builds the permission authority, the gate, the three policy sets and the protect module, in that order. `ZenithServer` calls it with the world's module state store; `ServerContext` calls it when no authority is passed. There is no other place that builds a policy set.
- The vanilla data tables stay process-wide, immutable singletons. `ServerResources.Load` forces and validates every one of them at boot in a named stage, so a bad data file stops the server before the world opens and the log names the stage. The default `FilterRegistry` is frozen after creation; `Add` on it throws. A test or a module that needs another grammar builds its own registry, as before.

**Why:**
- Explicit outputs make the module dependency a compile-time fact. The alternative, creating the four services before any module, would move species knowledge (the damage dispatch, the fish and undead tests) into the root.
- Plan 006 first proposed turning the data tables into an injected `GameData` instance. Rejected after measuring: they are immutable vanilla data, read in about 35 places including `Body`, `PotionTable`'s stack helpers and the static `MobDefinitions` used in species constructors. An instance would thread a parameter through all of them, and the only gain would be varying the data per test, which the existing optional parameters (`FilterRegistry? registry`, `EntityRules? rules`, `BiomeCatalog? biomes`) already allow. BDS also keeps its item, block and effect registries process-wide. What was actually wrong was lazy loading and one mutable instance; this fixes those.
- PocketMine builds registries as statics initialised on first use, and its issue tracker shows the matching failure mode (errors on first use). Dragonfly registers everything in `init()`, which fails at start. Zenith now takes Dragonfly's behaviour.

**Invariants:**
- `GameplayCompositionTests` (system order unchanged).
- `ServerServices` has no property with a setter. A test reflects over its properties and fails on any setter.
- Adding a filter test to `FilterRegistry.Default` throws (test).

**Non-goals:** A DI container; changing system order; removing the `Default` accessors.

**Deferred:** `Blocks.Current` stays a static set by `Blocks.Load`; the rule from step 1 is that block facts go on `BlockFamily`, not that `Blocks` becomes an instance. `MobDefinitions` stays static until step 5 (species as data) changes how definitions reach species.

**Verification:** Full suite; the new tests above. No real-client run.

**Status (November 2026):** Shipped. `Server/Composition/{GameplayComposition,EntityModule,WorldModule,ServerAuthority,ServerResources}.cs`, `Server/{ZenithServer,ServerContext}.cs`, `Gameplay/Filters/FilterRegistry.cs`.
