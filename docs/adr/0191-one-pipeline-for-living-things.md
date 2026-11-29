# ADR §191 — One pipeline for living things: a living-body handle, one effect system, one hazard system, one damage pipeline

> Part of the [decision log](README.md). Code and docs cite this record as `ADR §191`. Phase 7 of `plans/codebase-diagnosis-2026-11-28.md`: step 2 of plan 006.

**Context:** Measured at `30e9321`. ADR §174 gave players and mobs one `Body` (health, attributes, effects) but not one set of systems, so every mechanic of a living thing exists twice:
- **Effects:** `EffectSystem` (players) and `MobEffectSystem` (mobs) hold the same expiry and periodic rules, written twice.
- **Hazards:** `BurnSystem`, `FreezeSystem` and `AirSupplySystem` for players; `MobHazardSystem` for mobs. The same burning, freezing, drowning, lava and contact rules, written twice, with the mob counters kept in private dictionaries.
- **Damage:** `PlayerDamage` runs named stages and returns a `DamageBreakdown`. Mob damage goes through `DamageDispatch` with an untyped `Mitigate` hook and returns a bool.
- **Consequence:** a new effect or hazard is written twice or only for one side. The contact damage of ADR §189 had to be added to both.

**Choice:**
- **`Living` is the handle over a player or a mob.** It is a struct, so it is never allocated. It gives:
  - the `Body`, the position and the actor runtime id, and whether the body is alive;
  - the hazard counters: burning, freezing, air. A player keeps them on `Player`; a mob in an ECS component (`HazardState`), not in a system's dictionary;
  - the damage entry;
  - the wire sink: the owner's client for a player, and every in-game peer for both;
  - what exempts the body from a rule: Creative, an aquatic species, fire immunity, water breathing, leather against freezing.
  
  The player stays outside the ECS (ADR §99, §106).
- **One damage pipeline with BDS-named stages for both.** `DamagePipeline` runs the stages:
  - the gate, then the difficulty, for players;
  - fire immunity;
  - armour, for players;
  - Resistance;
  - absorption.
  
  It records them in a `DamageBreakdown`. Mob damage (`DamageDispatch.Apply`) runs the body stages, then hands the rest to the species. The species keeps its reaction: loot, knockback, a golem's anger (ADR §173). Mob damage returns the breakdown.
- **One `EffectSystem`** gives, refreshes, expires and runs periodic and instant effects for every living body. The player's effect intents (commands) stay its input. `MobEffectSystem` is deleted.
- **One `HazardSystem`** runs, for every living body, each tick:
  - fire and contact (ADR §189), including undead mobs burning in daylight;
  - freezing in powder snow;
  - lava;
  - breath under water.
  
  `Ignite` and `Extinguish` serve lightning, burning projectiles and water splashes. `BurnSystem`, `FreezeSystem`, `AirSupplySystem` and `MobHazardSystem` are deleted.

**Where the two sides had drifted, one rule now holds** (each one is called out because it changes behaviour for one side):
- A body immune to fire is never alight. That was the player rule; a fire-resistant mob used to show flames and take no damage.
- Water Breathing works for mobs too: it used to be read for players only.
- Lava hurts every tick the shared ten-tick damage window allows. Mobs used a separate ten-tick timer, which had the same effect.
- An aquatic mob that is set alight is put out at once.
- Mob effects and player hazards now tick in the slot of the one system. `EffectSystem` keeps the player's old place. `HazardSystem` runs where `MobHazardSystem` ran, before the world systems, so player hazards run earlier in the tick than before.

**Why:** PocketMine and Dragonfly run effects and environmental damage on a living-entity base that players and mobs share. A Zenith player is not an ECS entity, so a handle gives the same "write it once" without moving players into the ECS. A struct handle costs nothing per tick.

**Invariants:** The existing effect, burning, freezing, drowning, lava, contact and damage tests pass for players and mobs. New tests:
- one effect given through `Living` acts the same on a player and on a mob;
- a hazard counter survives on a mob without a system dictionary;
- mob damage returns a breakdown with the fire-immunity and Resistance stages.

**Non-goals:** Moving players into the ECS, and mob AI behaviours as data (plan 006, after step 5).

**Deferred:** None.

**Verification:** Full suite and Benchmarks build. Commits: 2a `3ded220` (damage pipeline), 2b `c160d2d` (effects), 2c the commit after them (hazards). New tests in `DamagePipelineTests`. Changed tests, all mechanically: the player-only tests build the systems through `IntentTestFixture.CreateEffectSystem`/`CreateHazardSystem`; the mob tests build `LivingBodies`; the composition order lists the one system of each kind; the ownership table names `Living` as the writer of a player's burning, freezing and breath.

**Status (November 2026):** Shipped. `Gameplay/Survival/{Living,EffectSystem,HazardSystem,Breathing,DamagePipeline,PlayerDamage}.cs`, `Gameplay/Entities/{DamageDispatch,LightningSystem,ProjectileSystem,ProjectileConfig,TransientActorSystem,EntityCommandSystem}.cs`, `Ecs/{Components,EntityRuntime}.cs`, `Gameplay/Inventory/ItemUseSystem.cs`, `Server/Composition/{EntityModule,WorldModule,GameplayComposition}.cs`; deleted `MobEffectSystem`, `MobHazardSystem`, `BurnSystem`, `FreezeSystem`, `AirSupplySystem`.
