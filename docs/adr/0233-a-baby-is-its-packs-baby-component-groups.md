# ADR §233 — A baby is its pack's baby component groups

> Part of the [decision log](README.md). Code and docs cite this record as `ADR §233`. Babies of `plans/architecture-2026-12-01.md` phase 10.

**Context:** Zenith had no baby mobs. A cow born of breeding was a full adult (the code said "no growth-to-adult stage"), and every zombie was an adult. ADR §229 left the baby zombie's speed (0.35) as a non-goal for that reason.

In the BDS pack:
- **Zombie:** `minecraft:entity_spawned` picks `minecraft:as_adult` (weight 9500), `as_baby` (425) or `as_baby_jockey` (75); both baby events add `minecraft:zombie_baby`. That group has `is_baby`, `movement` 0.35, `scale` 0.5, a `collision_box` of 0.98 × 1.96, and experience `12 + equipment`. Its loot is the zombie's, and it has no `ageable`: a baby zombie stays one.
- **Cow:** `entity_spawned` adds `minecraft:cow_baby` with weight 5 of 100. That group has `is_baby`, `scale` 0.5 and `ageable` (`duration` 1200 s, `grow_up` → `minecraft:cow_adult`). The loot and the death experience live only in `cow_adult`, so a calf drops nothing and gives nothing.

Falcon sets the client's BABY flag from `is_baby` and the scale from `minecraft:scale`.

**Choice:**
- **`bedrock-data pack-tables` writes `baby` into the rows that have one.** Zenith decides which species (the zombie and the cow), the groups that make the baby form (`groups`: the zombie's `zombie_default` and `zombie_baby`, the cow's `cow_baby`) and the group that marks it (`group`). The tool writes, from the pack:
  - `chance`: the share of `entity_spawned`'s weights that add the marking group, directly or through the triggered event, through nested `randomize` and `sequence` (5% for both);
  - `speed`: the baby form's `minecraft:movement`;
  - `collisionBox`: its `collision_box` times its `scale` (0.49 × 0.98 for the zombie, 0.45 × 0.65 for the cow), and `scale`;
  - `killExperience`: its death experience, 0 without one;
  - `drops`: whether the form has the species' `minecraft:loot`. A different table fails the run;
  - `growTicks`: `ageable`'s duration in ticks (24000 for the cow), -1 when it never grows up.

  A form without `is_baby` or `movement`, or an `entity_spawned` that never adds the group, fails the run.
- **`BabyForm` in `MobDefinition`**, and a shared `Baby` component (`EntityRuntime.Babies`) that holds the ticks left to grow up. This is a new shared ECS component: baby-ness cuts across movement, combat, loot and replication, which the shared stores already serve.
- **`MobCore`:**
  - `Spawn(x, y, z, baby)` attaches it. `DefinitionOf(id)` gives a baby the baby's box, so the melee reach (ADR §230), the eyes and a player's reach on it are the baby's.
  - `StepPerTick(id, movement)` gives a baby its own speed times the goal's multiplier, so a baby zombie runs 0.35 × 0.6196 a tick. `MobChase` stops a baby where its own body touches the player.
  - Its death rolls the baby's experience (12) and its loot only when the form drops it, so a calf drops nothing.
  - `GrowUp` counts a growing baby's ticks each tick (in `MobSystem`, before the species thinks). At zero the mob becomes the adult, and every peer that sees it is told.
- **When a mob is a baby:**
  - `/summon` and the natural spawner draw against the species' chance (`SpeciesRegistry.RollsBaby`, through `EntityModule.Add`'s spawn line), as BDS runs `entity_spawned` for both;
  - a cow born of breeding is a calf, as BDS's breeding spawns a baby;
  - a system's own `SpawnX` test helpers spawn adults, and `Spawn(…, baby: true)` spawns a baby.
- **The wire:**
  - `IEntityChannel.SendAddMob` takes a `MobForm` (baby, scale, width, height; the adult by default). The protocol sets the BABY flag (bit 11), the scale and the baby's box in the actor's metadata.
  - `SendMobForm` tells peers a mob grew up: flags, scale and box in one `SetActorData`.
  - `SendActorBurning` keeps the BABY flag, because it rewrites the flags whole.

**Why:** These are the pack's numbers and rules: how often a baby spawns, how fast it runs, how big it is, what it drops and when it grows up. Reading them makes a baby zombie the fast, small, rewarding mob it is in vanilla, and a calf a calf. The one shared component keeps the baby facts in one place for every species that has the form.

**Invariants:**
- `BabyFormTests`:
  - the zombie's and the cow's baby forms are the pack's, and the skeleton has none;
  - a baby zombie chases at 0.35 × 0.6196 a tick and is announced as a baby with its scale and box;
  - its melee reach is its own box (out of reach 1.37 away, where the adult is in);
  - its death gives 12 experience;
  - a calf drops nothing and, when its ticks run out, becomes a cow and its viewers are told;
  - a cow born of breeding is a calf;
  - spawning makes a zombie a baby about 5% of the time.
- `pack-tables` twice gives byte-identical files.
- **Test change:** `ZombieSystemTests`' no-projection test passes `ScriptedRandom.Scans()` and stands the zombie where the bodies touch. Since ADR §228 its 1 in 10 scan made it pass or fail by chance: with a target, the zombie stepped toward the player and a move was projected.

**Non-goals:**
- **The baby zombie jockey.** `as_baby_jockey` (75 of the 10000) adds the baby form and a ride on a chicken. Zenith has no chickens or riding mobs, so that draw spawns a plain baby: the baby chance is right, the mount is missing.
- **A baby's body height for walking and pathing.** The mover and the path search keep the species' body height (two cells for the zombie), so a baby zombie does not squeeze through a one-block gap. Both are per species today (`GroundMobBody`, `MobNavigator`), and making them per mob is a separate change.
- **Target choice's sight from a baby's eyes.** `MobTargetSelector` takes the species' eye height when it is made, so a baby chooses targets by the adult's line of sight; its melee and its own sight checks use its eyes.
- **Feeding to speed up growth, `follow_parent`, `pause_growth_items`.** The cow's calf grows on time alone. Following a parent is a behaviour Zenith's strolling species do not have.
- **Babies of the other species with baby groups** (villager, and the species not yet in Zenith). The villager's `baby` group changes its trades and schedule, which are another agent's area.
- **The client's baby sounds** (`IsBabyMob` in `LevelSoundEvent`). Zenith sends no mob ambient sounds.

**Deferred:** None.

**Verification:** `build/check.sh --full`; `pack-tables` run twice gives byte-identical files. Not checked against a real client: the BABY flag and scale follow Falcon's metadata and the protocol's flag numbering.

**Status (December 2026):** Shipped. `tools/bedrock-data/Commands/PackTablesCommand.cs`, `data/{mobs,manifest}.json`, `Ecs/{Components,EntityRuntime}.cs`, `Gameplay/Entities/{MobCore,MobDefinition,MobChase,MobSystem,ActorReplication,SpeciesRegistry,CowSystem,VillagerSystem,SkeletonSystem,MinecartSystem}.cs`, `Gameplay/Ports/{ClientPorts,ClientVocabulary}.cs`, `Gameplay/Survival/Living.cs`, `Packets/{AddActorPacket,SetActorDataPacket,EntityMetadata}.cs`, `Protocol/EntityProtocol.{Spawns,ActorData}.cs`, `Server/Composition/EntityModule.cs`, `zenith.Tests/BabyFormTests.cs`.
