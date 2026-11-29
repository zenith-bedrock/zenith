# ADR §193 — Species as data: collision boxes from the BDS entities, one registration per species, one actor spatial index, potions as data

> Part of the [decision log](README.md). Code and docs cite this record as `ADR §193`. Phase 7 of `plans/codebase-diagnosis-2026-11-28.md`: step 5 of plan 006.

**Context:** Measured at `d73630c`.
- **Hitboxes:** a species' hitbox was a C# `switch` (`MobDefinition.Dimensions`), typed by hand. Two values were wrong against the BDS entities: the iron golem is 2.9 tall, not 2.7; the cod is 0.6 wide, not 0.5. The zombie's and bat's spawn metadata repeated their sizes by hand again.
- **Registration:** a species was registered in up to three separate places in `EntityModule`:
  - its system with the tick;
  - its damage entry with `DamageDispatch`;
  - its damage-sensor events, checked in `MobCore`.
- **Finding the mobs near a point:** projectiles kept a spatial index of their own. Lightning, potion splashes, lingering clouds and explosions scanned every living mob.
- **Potions on projectiles:** a potion projectile carried its effects in a closure built per shot (ADR §179).

**Choice:**
- **`collisionBox { width, height }` in `mobs.json`** comes from the BDS entity's `minecraft:collision_box`, written by `bedrock-data pack-tables`. The species' default component groups are merged first, so a zombie is an adult.
  - The minecart has no BDS mob row. Its box is the vanilla pack's minecart entity's, kept in its row.
  - `MobDefinition.Dimensions` reads the data; the switch is gone. Every spawn's metadata, the zombie's and the bat's included, takes its size from the definition.
- **`RegisterSpecies`** registers a species once: its tick, its damage entry and its sensor check. Every species implements `ISpecies` (its definition and the events it handles), the minecart and the skeleton included. The sensor check moved from `MobCore` to `SpeciesChecks`. A new mob with existing behaviours is a row in `mobs.json` and one registration line.
- **One `ActorSpatialIndex`** of living mobs, on the entity runtime (`stores.Actors`), is built at most once per tick, by the first query of the tick, so every consumer shares one snapshot without a system of its own. Projectiles, lightning, potion splashes, lingering clouds and explosions ask it for the mobs near a point; none of them scans every mob. A mob spawned later in the same tick is found from the next tick, as projectiles already worked.
- **A potion projectile carries its potion as data** (`ProjectileConfig.Potion`, handed to the hit as `ProjectileHit.Potion`). `PotionImpact` holds one handler per kind (tipped arrow, splash, lingering) made once by `ItemUseSystem`, instead of a closure per shot.

**Why:**
- **Collision boxes:** the BDS entities pack is the source of truth for sizes, as it already is for health, families and loot (ADR §187).
- **One spatial index:** Dragonfly and PocketMine keep one entity index per world or chunk that every area query uses. A per-system index or a full scan is the drift plan 006 step 5 names.

**Invariants:** Tests:
- every species has a positive collision box, and the golem and cod match BDS;
- a row without a box fails to load;
- a new species needs one registration line, and a sensor event no system handles fails at boot;
- the area queries find exactly the mobs a full scan finds;
- a splash and a tipped arrow apply their potion from data.

**Non-goals:** Mob AI behaviours as data (plan 006, after this step).

**Deferred:** None.

**Verification:** Full suite and Benchmarks build; `bedrock-data refresh --check` passes. Commits: 5a `45a1cb9` (collision boxes), 5b `5ec5f9c` (actor index), 5c the commit after them (species registration, potions as data). Changed tests: the sensor-event test calls `SpeciesChecks`, and the tipped-arrow test builds its handler from `PotionImpact`.

**Status (November 2026):** Shipped. `Gameplay/Entities/{MobDefinition,MobSystem,MobCore,SkeletonSystem,MinecartSystem,CreeperSystem,ActorSpatialIndex,PotionImpact,ProjectileSystem,ProjectileConfig,LightningSystem,TransientActorSystem}.cs`, `Gameplay/WorldInteraction/Explosion.cs`, `Gameplay/Inventory/ItemUseSystem.cs`, `Ecs/EntityRuntime.cs`, `Packets/{EntityMetadata,AddActorPacket}.cs`, `Protocol/EntityProtocol.Spawns.cs`, `Server/Composition/EntityModule.cs`, `data/mobs.json`, `tools/bedrock-data/Commands/PackTablesCommand.cs`.
