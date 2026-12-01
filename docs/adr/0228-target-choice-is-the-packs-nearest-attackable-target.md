# ADR §228 — Target choice is the pack's `nearest_attackable_target`

> Part of the [decision log](README.md). Code and docs cite this record as `ADR §228`. Phase 10d-1 of `plans/architecture-2026-12-01.md`.

**Context:** Four species chose their targets with hand-set numbers and four copies of the code:
- `ZombieSystem` and `SpiderSystem` called `GroundMobBody.FindOrAcquireTarget` with a `DetectionDistance` of 24 and 20;
- `CreeperSystem` had its own copy with 16;
- `SkeletonSystem` re-picked the nearest visible player every tick, with 20.

A chased target was kept while in range and never forgotten when unseen (a non-goal of ADR §216). In the BDS pack, all four choose with `minecraft:behavior.nearest_attackable_target`:
- zombie: `within_radius` 25, `must_see`, `must_see_forget_duration` 17, `reselect_targets`, and a player entry with `max_dist` 35;
- skeleton: `must_see`, `reselect_targets`, no radius;
- creeper: `must_see`, no radius;
- spider: only in the component group `minecraft:spider_hostile`, with `must_see` and `attack_interval` 5..5.

None of the four has `minecraft:follow_range`.

Falcon's `NearestAttackableTargetGoal` (with `BehaviorGoals.cpp` and `MobActor::getFollowRange`) runs the component as follows:
- **Range:** `within_radius` when positive, else the follow range (16 without the component).
- **Entries:** each `entity_types` entry chooses within its own `max_dist` (else the range), with its own `must_see` (else the component's, false by default).
- **Keeping a target:** a chosen target is kept while within the range. With `must_see`, each tick out of sight counts, sight resets the count, and a count above `must_see_forget_duration` × 20 (3 s by default, truncated) drops it.
- **Reselect:** with `reselect_targets`, a mob that keeps a target looks for the nearest every `scan_interval` ticks and switches if it is another one.
- **Scan:** a mob without a target looks with a 1 in `scan_interval` chance each tick (10 by default).
- **Same tick:** a target dropped in a tick can be replaced in the same tick (the goal selector stops goals before it starts them).

**Choice:**
- **`bedrock-data pack-tables` writes `targeting` into the rows that have it.** Zenith decides which rows: the zombie, the skeleton, the creeper and the spider.
  - The golem and the enderman pick targets their own way (provoked, aggravated) and keep their code.
  - When the component lives only in a group, the row names it (`group`, Zenith's choice, like `rangedAttack.hardGroup`). The spider's is `minecraft:spider_hostile`.
  - From the merged components, the tool writes:
    - `range`, resolved as Falcon does, including `follow_range`;
    - `playerRange` and `mustSee`, from the player entry (the one whose filters test `is_family player`);
    - `forgetTicks`, `reselect` and `scanInterval`.
  - A component with no player entry, or with more than one, fails the run.
- **`MobDefinition.Targeting` is a `TargetingProfile`.** The values are:
  - zombie: 25 / 35 / must see / 340 ticks / reselect;
  - skeleton: 16 / 16 / must see / 60 / reselect;
  - creeper and spider: 16 / 16 / must see / 60 / no reselect;
  - all four scan every 10 ticks.
- **One `MobTargetSelector` does choice, keeping, forgetting, reselect and the scan, in that order.**
  - Each species gets it from `MobCore.CreateTargetSelector`, which draws the scan chance from the species' random.
  - The per-mob state is a `TargetSelection` (target, unseen ticks, reselect ticks) in the species' own state component: `ZombieState`, `SpiderState`, `CreeperState` and `SkeletonState`.
  - `GroundMobBody.FindNearest` is the one nearest-player search, with sight optional.
- **Removed:** `GroundMobBody.FindOrAcquireTarget`, the creeper's copy of it, the skeleton's per-tick re-pick, and the four `DetectionDistance` constants.
- **Chase and melee still check their target's distance, now against the profile's `MaxRange`.** A chosen target is never farther than that.
- **The skeleton shoots only at a target it sees.** It now keeps an unseen target until it forgets it, and Falcon's `RangedAttackGoal` fires only with the target in sight, so ADR §216's rule that it never aims at what it cannot see still holds.
- **The `mobs.json` note and its manifest `source`** name `behavior.nearest_attackable_target` and `follow_range`.

**Why:** These numbers are BDS's, so they belong in the data that `refresh --check` verifies. One selector replaces four copies, and porting Falcon's goal rather than its outline brings the forget timer, reselect and the scan chance with it.

**Invariants:**
- `TargetChoiceFromPackTests`:
  - the four profiles are the pack's, and the golem and the enderman have none;
  - a target unseen for more than the forget time is dropped, and one seen again before it is kept, with the count reset;
  - a player beyond the range is not chosen;
  - a zombie chooses a player within `max_dist` 35 but keeps one only within its radius 25;
  - a mob without a target draws 1 in 10 and chooses only on a 0, and a mob that keeps its target draws nothing;
  - with reselect, a nearer player replaces the target on the tenth tick, and the creeper (no reselect) keeps its first;
  - a walled-in zombie keeps its target for 340 unseen ticks and drops it on the 341st.
- Running `pack-tables` twice gives byte-identical `mobs.json`, and `manifest` records it.

**Behaviour changes:**
- **Ranges:**
  - the zombie chooses within 35 and keeps within 25, where before both were 24;
  - the spider and the skeleton use 16, where before it was 20;
  - the creeper is unchanged at 16.
- **Forgetting and keeping:** an unseen target is forgotten after 17 s (zombie) or 3 s (the others). The skeleton now keeps its target instead of re-picking every tick, and reselects every 10 ticks.
- **Scan chance:** a mob without a target finds one with a 1 in 10 chance each tick, so it is no longer certain on the first tick.
- **Test changes:**
  - the 23 tests that needed a target on the first tick (22 found by running the mob tests with the scan never firing, and `GravityNoticeTests`' creeper blast found by the full suite) pass a `ScriptedRandom` whose scan draw always fires, with a comment citing this record; a seed they had still drives every other draw, and their intent is unchanged;
  - the tests that read a species' target read `state.Target.PlayerRuntimeId`;
  - no test distance depended on the old ranges.

**Non-goals:**
- **Other target families.** Only the player entry is read. The pack's entries for villagers, iron and snow golems and baby turtles are not modelled, because the species choose only players today.
- **The spider's `attack_interval` (5..5).** Falcon's goal does not read it, and what BDS does with it was not verified, so it is not ported. The tool reports it.
- **The disguise head.** Falcon halves the range against a player who wears the species' own head. Zenith has no mob heads.
- **Creative and Spectator players.** Falcon's `canTarget` skips them, but the selector keeps the existing rule: in the game and alive. Game-mode filtering for mobs is a separate change.
- **The creeper's fuse without sight.** Falcon's `SwellGoal` needs sight. Zenith's creeper fuses on distance alone, as before; that moves with the attacks in 10d.
- **Moved to 10d-2 and later:** the chase stop distance, `MovePerTick`, the skeleton's keep-distance (`MinimumRange`) and the golem's `DetectionDistance` are still in code until chase, movement and the attacks are pack data.

**Deferred:** None.

**Verification:** `build/check.sh --full`; `pack-tables` run twice gives byte-identical files.

**Status (December 2026):** Shipped. `tools/bedrock-data/Commands/PackTablesCommand.cs`, `data/{mobs,manifest}.json`, `Ecs/{TargetSelection,ZombieState,SpiderState,CreeperState,SkeletonState}.cs`, `Gameplay/Entities/{MobTargetSelector,GroundMobBody,MobCore,MobDefinition,ZombieSystem,SpiderSystem,CreeperSystem,SkeletonSystem}.cs`, `zenith.Tests/{TargetChoiceFromPackTests,ZombieSystemTests,SpiderSystemTests,CreeperSystemTests,SkeletonSystemTests,MeleeAttackTests,MobSightAndReachTests,EnvironmentPolicyTests,ExplosionTests,LightningAndProjectileTests,GravityNoticeTests}.cs`; `CowSystem`, `GolemSystem` and `VillagerSystem` only lose `GroundMobBody`'s unused player list.
