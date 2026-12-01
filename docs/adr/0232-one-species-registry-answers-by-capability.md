# ADR §232 — One species registry answers by capability

> Part of the [decision log](README.md). Code and docs cite this record as `ADR §232`. Phase 10e of `plans/architecture-2026-12-01.md`.

**Context:** After ADR §193, a species had one `RegisterSpecies` line in `EntityModule` for its sensor check, damage entry and tick. Everything else that asked about species was still kept by hand there:
- **`HazardSystem` took three lambdas:**
  - `isAquatic` was `fish.Owns`;
  - `isUndead` was `zombie.Owns(id) || skeleton.Owns(id)`;
  - `breathOf` searched a hand-kept `breathers` array of eleven species.
- **`MobDirectory`** (the `type=` selector) had eleven `Register(name, owns)` lines.
- **`MobSpawner`** (`/summon` and natural spawning) had eleven `Register(name, spawn, count)` lines, each with its own lambda and a species-specific `SpawnX` method. Three of them had no live count.

Adding a species meant editing four lists in one file, and the undead and aquatic facts were in code although the pack says them: `minecraft:type_family` has `undead` for the zombie and skeleton and `aquatic` for the fish.

**Choice:**
- **Each `mobs.json` row has an `id`:** the name `/summon`, the `type=` selector and the spawn table use (`zombie`, `iron_golem`, `villager`, …).
  - It is Zenith's choice, because the BDS entity file name is not always that name (`villager_v2`).
  - `bedrock-data pack-tables` keeps it. The loader requires it lower-case and unique; a row without one (a test's own rows) goes by its name in lower case.
- **`ISpecies` gains `Spawn(x, y, z)` and `Count`.** `MobSystem` implements them once; the villager, the skeleton and the minecart, which add more than the state component at spawn, implement their own. The species-specific `SpawnX` methods stay as test conveniences that call `Spawn`.
- **`SpeciesRegistry`:**
  - holds every species, by id;
  - answers by capability from the species' pack data: `IsAquatic` and `IsUndead` from the type families, `BreathOf` from `breathable`, `IsRanged` from `rangedAttack`;
  - answers `SpeciesOf(entity)` and `Find(id)`.
- **`EntityModule.Add(species)` is the one registration line.** It checks the sensors, registers the damage entry and the tick, adds the species to the registry, the selector directory and the spawner, with its live count. The tick order is the order of the lines, as before.
- **`HazardSystem` takes the registry** in place of its three `Func` parameters. The `breathers` array and the lambdas are gone.
- **Every species now has a live count in the spawner.** Where one was missing (golem, fish, minecart), nothing read it, because natural spawning names only species that had one.

**Why:** The facts the hazards ask for are the pack's, so the registry reads them from the data. A species no longer has to be added to an array to drown, or to an `||` to burn. One line per species is the plan's "adding a species touches its row, its own system if it has unique behaviour, and one registration line".

**Invariants:**
- `SpeciesRegistryTests`:
  - every shipped species is registered once, under its row's id;
  - the zombie and skeleton are undead, the fish aquatic, the skeleton ranged, and the golem breathes nothing;
  - two species with one id fail composition;
  - a species added with one line drowns, burns or not by its data alone (a test species with an `undead` family burned in daylight; since ADR §234 the test species has `burns_in_daylight`).
- `GameplayCompositionTests` still finds exactly the eleven ids registered for `/summon`.
- `HazardSystem`'s existing tests (burning, breathing, light, body) pass through the registry.

**Non-goals:**
- **Generating the species systems.** A species with behaviour of its own still has its system. The registry is the composition seam, not a factory of systems from data.
- **The skeleton on `MobSystem`.** The skeleton keeps its own tick loop (its shot is ordered after its move and gravity). Moving it onto the base class is a separate refactor with no behaviour change, and it implements `ISpecies` directly as before.

**Deferred:** None.

**Verification:** `build/check.sh --full`; `pack-tables` run twice gives byte-identical files.

**Status (December 2026):** Shipped; the sun's burning moved from the `undead` family to `minecraft:burns_in_daylight` in ADR §234. `tools/bedrock-data/Commands/PackTablesCommand.cs`, `data/{mobs,manifest}.json`, `Gameplay/Entities/{SpeciesRegistry,MobSystem,MobDefinition,SkeletonSystem,MinecartSystem,VillagerSystem}.cs`, `Gameplay/Survival/HazardSystem.cs`, `Server/Composition/EntityModule.cs`, `zenith.Tests/{SpeciesRegistryTests,BodyTests,BreathingFromPackTests,LightConsumerTests}.cs`.
