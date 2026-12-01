# Phase 10 — the core grows by data, not by hand (2026-12-01)

- **Status:** PLANNED. Phase 9d is paused after ADR §222 (totem): the shield waits for 10c, because it is a damage stage.
- **Why now:** phase 9 brought the base to BDS one rule at a time, and each rule cost more than it should have. The cost came from the same few places every time.
  - A fidelity fix touched several species by hand: the 3D reach and sight of ADR §216 went into four copies of the targeting code.
  - Values from the BDS pack were compiled into C#: ADR §221 put the mob arrow's power, the skeleton's interval and the shot's uncertainty in `ProjectileConfig` and `SkeletonSystem`.
  - A new rule grew the damage function in place: the totem in ADR §222. The shield would be one more branch.
  - The build-and-test loop slowed every step:
    - a stale test assembly hid a compile error (`308946c`);
    - the test world had no resident columns, which several mob tests relied on without knowing (ADR §216);
    - builds took up to 10 minutes on a loaded machine, and MSBuild once ran out of memory.
- **Direction:** the same as phase 9. Zenith keeps its own architecture and DX, and its base follows BDS. Here that means a species, a projectile or a damage rule is what the BDS pack and Falcon say it is, read from data, with code only where a rule is genuinely code.
- **Rules (as phase 9):**
  - each step opens with its ADR;
  - commits stay around 800 lines;
  - the full suite stays green;
  - behaviour does not change unless a step says so, and every existing test keeps passing unchanged or is changed in the same commit with the reason;
  - nothing is pushed unless asked.

## Findings

Measured on `ab37bb2`..`f5d10d1` (2026-12-01). They come from this phase 9 work, not from a separate audit.

### 1. Mobs are hand-written code, not pack data (HIGH)
- **Nine species systems** carry their own constants:
  - `DetectionDistance` is 16, 20 or 24 by species;
  - `MovePerTick`, `MinimumRange`, `SpawnDistance` and the despawn radius are hand-set too.
- **Target choice exists four more times beside `GroundMobBody`'s:** `CreeperSystem`, `SkeletonSystem`, `GolemSystem` (provoked) and `EndermanSystem` (aggravated). ADR §216 had to change each one.
- **In BDS these are pack components**, and Falcon reads them as components: `minecraft:behavior.nearest_attackable_target` (`within_radius`, `must_see`, `must_see_forget_duration`), `minecraft:follow_range`, `minecraft:movement`, `minecraft:behavior.melee_attack`, `minecraft:behavior.ranged_attack` and `minecraft:shooter`.
- **`mobs.json` already takes some fields from the pack** through `bedrock-data pack-tables` (ADR §187): health, families, attack, loot, experience, sensors, `collisionBox` and `breathable`. The rest still comes from the rows' own hand-set fields or from code.
- **Adding a species means** a new system class plus edits in `EntityModule`, where the species list now exists twice: the `RegisterSpecies` calls and the `breathers` array of ADR §220.

### 2. Pack values compiled into code (HIGH)
- **`ProjectileConfig`** hard-codes each projectile's `power`, `gravity`, `inertia`, `angle_offset` and uncertainty (ADR §221).
- **`SkeletonSystem`** hard-codes the pack's `attack_interval` and `attack_range`.
- **`bedrock-data refresh --check`** cannot see these. A BDS update that changes them would drift silently, which the manifest exists to prevent (ADR §185).

### 3. The damage pipeline grows in place (MEDIUM)
- **`PlayerDamage.ApplyCore` is one procedural chain.** In order: the Creative gate, difficulty, fire immunity, armour, resistance, the totem, then the health change. The shield, enchantments and future rules would each be another branch in it.
- **Mobs take damage on another road** (`MobCore.TryApplyDamage` through `DamageDispatch`), sharing only the `DamagePipeline` helpers. The phase 9 audit found player melee on mobs skipping `DamageDispatch.Apply`.
- **The `ApplyCore`/`Conclude` split** grows an outcome enum (`SavedByTotem` in ADR §222). `Conclude` had no clock until ADR §222 threaded the tick through the result.

### 4. Composition by loose lambdas (MEDIUM)
- **`HazardSystem` takes three `Func<EntityId, …>`s** (`isAquatic`, `isUndead`, `breathOf`) assembled by hand in `EntityModule`.
- **Each new species capability** adds another parameter and another hand-kept list.

### 5. The build-and-test loop is heavy (MEDIUM, felt daily)
- **One test project holds 2,103 tests in 299 files**, so any change rebuilds all of it.
- **The full suite takes about 2.5–3 minutes**, and builds took up to 10 minutes on a loaded machine.
- **`dotnet test --no-build` after a failed build runs the stale assembly.** This hid a compile error once (`308946c`).
- **`IntentTestFixture`'s world starts with no resident column.** Every block reads as the unknown edge, so tests about sight, movement or breath depend on that unless they call `OpenField` (ADR §216).
- **`docs/dx.md` already describes the fast inner loop** (`Category!=Integration&Category!=Timing`), but no single command builds, stops on a build error and then tests.

### Not a blocker
The client ports (78 `Send…` methods) mean a new packet touches the packet, the port, the protocol implementation and sometimes a test. It is verbose, but it is the price of the gameplay/protocol separation (ADR §49), and it has not slowed any phase 9 step.

## Steps

1. **10a — One command for the inner loop, and a test world that is a world.**
   - **A script (`build/check`, PowerShell and sh)** builds the solution, stops on any build error, then runs the tests: by default the fast filter, `--full` for everything. `docs/dx.md` points to it.
   - **`IntentTestFixture` makes the origin's flat columns resident by default.** A test that needs the unknown edge asks for it by name, and `OpenField` goes away.
   - **Done when** a broken test file fails the script before any test runs, and the mob tests pass without `OpenField`.
2. **10b — Pack-owned projectile and ranged-attack values.**
   - **`bedrock-data`** writes a `projectiles.json` with each projectile entity's `minecraft:projectile` fields (power, gravity, inertia, liquid inertia, angle offset, uncertainty, and the impact damage where the pack gives it).
   - **It also writes the ranged species' `attack_interval`, `attack_range` and `shooter`** into their `mobs.json` rows.
   - **`ProjectileConfig` and `SkeletonSystem` read them**, and the manifest records both files.
   - **Done when** no pack number from ADR §221 is left in C#, and `refresh --check` catches a changed value.
3. **10c — One damage pipeline for players and mobs.**
   - **The stages become an ordered list**, each a small type with one decision: the gate, difficulty, fire immunity, shield (new), armour, resistance, absorption, totem, then health.
   - **The list runs for a player and for a mob** over the same `Living` body, with the player-only and mob-only stages declared as such.
   - **Each damage result carries its tick and the facts a stage recorded**, so the concluding step needs no threading.
   - **Player melee on mobs goes through it.**
   - **The shield (9d) lands here as one stage**, with the second metadata flags field it needs (flags 72 and 73).
   - **Done when** `DamageBreakdown` records every stage for both kinds of body, the existing damage tests pass unchanged, and the shield works.
4. **10d — Mob behaviour from pack components.**
   - **`bedrock-data`** writes each species' behaviour components into its `mobs.json` row: `nearest_attackable_target` (radius, `must_see`, `must_see_forget_duration`), `follow_range`, `movement`, `melee_attack` and `ranged_attack`.
   - **Shared behaviour systems run those components:** target choice, chase, melee, ranged and keep-distance. Each species system keeps only what is truly its own, such as the creeper's fuse, the enderman's teleport and the golem's provocation.
   - **This is one move per behaviour, each its own commit:** target choice first (it removes the four copies of ADR §216), then chase, then the attacks.
   - **The unseen-target forget timer**, a non-goal of ADR §216, lands with target choice.
   - **Done when** `DetectionDistance`, `MovePerTick` and the attack ranges are gone from the species systems, and a species' behaviour changes by editing data.
5. **10e — One species registry.**
   - **Composition registers each species once** in a registry that answers by capability (breathes water, undead, aquatic, ranged), instead of hand-kept lists and lambdas.
   - **`HazardSystem` and the other consumers ask the registry**, and the `breathers` array and the `Func` parameters go.
   - **Done when** adding a species touches its own row in `mobs.json`, its own system if it has a unique behaviour, and one registration line.

10a goes first because every later step pays the build-and-test cost. 10b is small and removes drift risk at once. 10c comes before 10d because the shield waits for it. 10d is the largest, done one behaviour at a time. 10e closes it.

After phase 10, phase 9 resumes at 9d (minecart rails, then the bow), on the new pipeline and registry.

## Progress

- **10a — done (ADR §223, `8d9adb8`, `fe17edc`).**
  - `build/check.ps1` and `build/check.sh` build, stop on a build error before any test runs (checked with a deliberately broken test file), then run the fast loop or `-Full`.
  - `IntentTestFixture` makes the origin's flat columns resident; `OpenField` is gone. The main test assembly runs in about 21 s with it, and a full run with the build took 84 s.
  - Shell scripts stay LF on every checkout (`.gitattributes`).
- **10b — done (ADR §224).**
  - `bedrock-data pack-tables` writes `data/projectiles.json` and the skeleton's `rangedAttack`; regenerating reproduces both byte for byte.
  - `ProjectileConfig` and `SkeletonSystem` read them; `GravityPerTick` and the interval and range constants are gone. Behaviour unchanged.
- **10c — done (ADR §225–§227).**
  - The damage stages are one ordered list for players and mobs (§225); behaviour and breakdowns unchanged.
  - A player's melee on a mob goes through the stages, so a mob's Resistance applies to it (§226).
  - The shield is a stage (§227), with the metadata FLAGS_2 field, the item cooldown packet and the attacker's push. Built by a subagent from a full brief and reviewed here.
- **10d-1 — done (ADR §228).** Target choice for the zombie, spider, skeleton and creeper comes from the pack's `nearest_attackable_target`, run by one `MobTargetSelector` as Falcon does; the four `DetectionDistance` constants and the duplicated target code are gone. Built by a subagent from a full brief and reviewed here. Next: 10d-2 (chase and movement), 10d-3 (the attacks).
- **10d-2 — done (ADR §229).** Movement speed, the chase goals' speed multipliers and follow range come from the pack; one `MobChase` runs Falcon's melee and ranged move rules, with a walk of 0.6196 × speed a tick derived from Falcon's MoveControl and drag. The hand-set `MovePerTick`s, the skeleton's keep-distance and the golem's detection are gone. Not yet checked against a real client. Built by a subagent and reviewed here. Next: 10d-3 (the attacks).
- **10d-3 — done (ADR §230).** The melee attack is the pack's `melee_box_attack` as Falcon runs it: damage, cooldown, a box reach of `horizontal_reach` and a `melee_fov` view cone, with a cooldown that starts full. The creeper's fuse is `behavior.swell` (2.5 to start, 6 to stop, with sight) and its `explode` groups, counting up and down as Falcon's `SwellGoal`. The iron golem throws with its `apply_knockback_rules`, and its invented enrage and slam are gone. The hand-set reach, cooldown, fuse and power constants are gone. The spider's leap and the creeper's melee are non-goals because Falcon's goal selector never starts them. Not yet checked against a real client. Next: pathfinding (ADR §231), then 10e.
- **Pathfinding — done (ADR §231).** The chasing species walk paths from their pack navigation component, found by a port of Falcon's A* (`PathFinder`) and followed by its navigation rules (`MobNavigator`): walls, steps, drops of up to three blocks, water avoided or crossed, lava never, damaging blocks avoided or costed, wall climbing for the spider, closed doors as walls, unknown columns never entered, partial paths for unreachable targets, and re-path throttling. Searches are bounded (16 nodes a block of follow range, four a tick for the world) and allocate nothing; `PathfindingBenchmarks` measures them. Opening and breaking doors, ladders and swimming are non-goals with their reasons. Next: 10e.
- **10e — done (ADR §232).** Each species is registered once: `EntityModule.Add(species)` checks its sensors and registers its damage entry, tick, registry entry, selector name and `/summon` spawn with a live count. `SpeciesRegistry` answers aquatic, undead, ranged and what a mob breathes from the species' pack data; `HazardSystem` asks it, and the `breathers` array and the `Func` parameters are gone. Each `mobs.json` row has its `id`. Adding a species is its row, its system if it has behaviour of its own, and one `Add` line.
- **Babies — done (ADR §233).** The zombie's and the cow's baby forms are their pack component groups: spawned at the pack's 5% (by `/summon` and natural spawning), at the baby's speed and size, with its experience (a baby zombie 12) and drops (a calf none), shown to clients with the BABY flag and scale. A calf, also born of breeding, grows up after the pack's 24000 ticks. The jockey's mount, a baby's own body height for walking and pathing, and feeding are non-goals with their reasons.
- **More species — husk and stray (ADR §234).** Each is a `mobs.json` row, a class that only names its system (`HuskSystem` is the zombie's, `StraySystem` the skeleton's) and one `Add` line. The husk's hit leaves its pack hunger (attack effects are now pack data), and the sun burns by `minecraft:burns_in_daylight`, which spares the husk. Still to do, each needing behaviour of its own: the drowned (swimming navigation), the witch (potions), the slime (jumping and splitting), the pig, sheep and chicken (a data-driven passive system with breeding, shearing, eggs) and the wolf (taming).
