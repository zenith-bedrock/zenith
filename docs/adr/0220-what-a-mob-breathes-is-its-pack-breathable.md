# ADR §220 — What a mob breathes is its pack `minecraft:breathable`

> Part of the [decision log](README.md). Code and docs cite this record as `ADR §220`. Phase 9d of `plans/fidelity-2026-11-30.md`.

**Context:** The phase 9 audit found, and the code confirmed, that every mob except fish drowned with its head under water. In the BDS pack (1.26.50 entities):
- zombies and skeletons have `minecraft:breathable` with `breathes_water: true`, so they never drown;
- the iron golem has no `minecraft:breathable` at all.

Falcon's `MobActor::_tickBreathing` returns early for a mob without the component: it does not breathe and cannot drown. It refills breath 5 a tick, against Zenith's 4.

**Choice:**
- **`mobs.json` carries `breathable`** (`breathesAir`, `breathesWater`, `totalSupply` in seconds), written by `bedrock-data pack-tables` from each species' entity. The component's own defaults (air, not water, 15 s) apply to fields it omits. An entity without the component gets no field: the iron golem and the minecart.
- **`MobDefinition.Breath`** is that profile, or null for a species that does not breathe.
- **`HazardSystem` asks each mob's species** (`breathOf`):
  - under water, a body breathes if its species breathes water, or under Water Breathing;
  - out of water, it breathes if its species breathes air;
  - a species with no profile is skipped;
  - a player breathes as the default profile.
- **Breath refills 5 a tick** (`Breathing.RefillPerTick`), toward the species' `totalSupply` in ticks.

**Why:** Drowning is pack data in BDS. Reading it means a zombie in a lake behaves as it does in vanilla, and a new species needs no code.

**Invariants:** `BreathingFromPackTests`:
- the zombie, skeleton, cow, fish and golem profiles are the pack's;
- breath refills 5 and runs down 1;
- under water, a zombie keeps its breath while a cow loses it.

`FluidPhysicsTests` still covers player and cow drowning.

**Non-goals:**
- **Fish on land.** The fish is still an aquatic species that no hazard touches (ADR §191), so it does not suffocate on land, although its profile says it breathes only water.
- **Conduit Power and lava breathing.** Conduit Power does not exist, and lava breathing (`breathes_lava`) is not read.

**Deferred:** None.

**Verification:** Full suite.

**Status (December 2026):** Shipped. `tools/bedrock-data/Commands/PackTablesCommand.cs`, `data/{mobs,manifest}.json`, `Gameplay/Entities/MobDefinition.cs`, `Gameplay/Survival/{Breathing,HazardSystem}.cs`, `Server/Composition/EntityModule.cs`, `zenith.Tests/BreathingFromPackTests.cs`.
