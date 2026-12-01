# ADR §229 — Movement and chase are the pack's

> Part of the [decision log](README.md). Code and docs cite this record as `ADR §229`. Phase 10d-2 of `plans/architecture-2026-12-01.md`.

**Context:** After ADR §228, how mobs walk was still set by hand in code:
- each species' `MovePerTick`: zombie 0.08, spider 0.11, creeper 0.08, golem 0.07, skeleton 0.07, cow 0.05, villager 0.04 blocks a tick;
- the chase stop distance: zombies, spiders and the golem stopped at their melee reach (2.25, 2.5). The creeper walked straight with no side-step, and the golem had its own copy of the chase;
- the skeleton's keep-distance: `MinimumRange` 5, `RetreatBelowRange` 5 and `ApproachAboveRange` 10. The code's Phase XXIII note called them "not a tuned value". `MinimumRange` also stopped it shooting under 5 blocks;
- the golem's `DetectionDistance` 20, both to be provoked and to keep a target.

In the BDS pack:
- **`minecraft:movement`:** zombie 0.23 (`zombie_adult`; the baby is 0.35), spider 0.3, skeleton 0.25, creeper 0.2, iron golem 0.25, cow 0.25, villager 0.5.
- **Chase goals:** the zombie, the spider (in `minecraft:spider_angry`) and the golem chase with `behavior.melee_box_attack`, which has no `speed_multiplier`. The creeper chases with `behavior.melee_attack`, `speed_multiplier` 1.25.
- **The skeleton** moves with `behavior.ranged_attack`: `attack_range` 0..15, no `speed_multiplier`, no `target_in_sight_time`.
- **The cow and the villager** stroll with `behavior.random_stroll`, `speed_multiplier` 0.8 and 0.6.
- **`minecraft:follow_range`:** golem 64, villager 128, none for the others.

Falcon turns these into motion as follows:
- **Goal speed:** `BehaviorGoals::_create` gives every goal `minecraft:movement` × its `speed_multiplier` (1 by default).
- **Melee chase:** `MeleeAttackGoal` (and `MeleeBoxAttackGoal`) runs while the target is within the follow range (`canUse`, 3D, 16 without the component). It paths to the target's position: it does not stop at its reach. A mob and its target are kept apart by `ActorPushSystem`.
- **Ranged movement:** `RangedAttackGoal::_move` has three cases.
  - A target nearer than `attack_range` min: back away to half a block beyond it.
  - A target farther than `attack_range` max, or seen for fewer ticks than `target_in_sight_time` (1 s by default): follow it.
  - Otherwise: stop and face it. It shoots only beyond the min radius.
- **One tick of walking:**
  - `MoveControl` adds 0.33 × speed toward the next path point, but only while the horizontal motion is at most √0.4756 × speed.
  - Before the move, `PreMoveTravelVelocitySystem` keeps 0.6^0.5574929506502402 of it on ground of the default friction 0.6, then 0.95 of that (air friction). That is 0.71457 kept a tick, for a mob with no friction components.
  - From rest the motion settles into a four-tick cycle: 0.5072, 0.5982, 0.6633, 0.7098 × speed. Its mean is **0.6196 × speed** blocks a tick.

**Choice:**
- **`bedrock-data pack-tables` writes `movement` into the rows that have it.** Zenith decides which rows and which goal moves each species:
  - the zombie, the spider (`group` `minecraft:spider_angry`) and the golem: `melee_box_attack`;
  - the creeper: `melee_attack`;
  - the skeleton: `ranged_attack`;
  - the cow and the villager: `random_stroll`.

  The tool writes `speed` (`minecraft:movement`), `speedMultiplier` (the goal's, 1 by default) and `followRange` (16 without the component). A row without `minecraft:movement`, without its goal, or with a speed given as a range fails the run.
- **`rangedAttack` gains `rangeMin` and `inSightTicks`.** They come from `attack_range` min (else `attack_radius_min`) and `target_in_sight_time` × 20, truncated, as Falcon's `rangedSettings` reads them. `range` now falls back to `attack_radius` as well.
- **`MobDefinition.Movement` is a `MovementProfile`.** Its `StepPerTick` is `GroundMobMovement.WalkStepPerTick(speed × multiplier)`.
  - The mapping is 0.6196 blocks a tick per unit of speed, computed at start-up from Falcon's constants (0.33, 0.4756, 0.6^0.5574929506502402, 0.95), not typed in.
  - Zenith moves mobs kinematically, one step a tick, with no momentum. The closest faithful step is the mean of the cycle Falcon's controls settle into on level ground.
  - The values: zombie 0.1425, spider 0.1859, skeleton and golem 0.1549, creeper 0.1549 (0.2 × 1.25), cow 0.1239, villager 0.1859.
- **One `MobChase`, from `MobCore.CreateChase`, moves every walking chaser:**
  - **`Melee`:** while the target is within the follow range in 3D, step toward it, sliding around obstacles (`GroundMobBody.ChaseTarget`). Stop where the bodies touch: half the mob's width plus half the player's, 0.6 for the zombie. That is the closest mapping of Falcon's "walk to the target, pushed apart", because Zenith has no push between a mob and a player.
  - **`Ranged`:** Falcon's three cases, with the sight count in `SkeletonState.SeenTicks`. The count rises each tick in sight, and sight lost or no target resets it. The mob always ends facing the target.
- **What each species uses:**
  - The zombie, the spider, the creeper (between its fuse checks) and the golem call `Melee`.
  - The skeleton calls `Ranged`. Its shot is refused only under `rangeMin`, which is 0.
  - The cow and the villager stroll their `StepPerTick`.
- **The golem keeps its target within its follow range, 64, in 3D**, as Falcon's `DefendVillageTargetGoal::canContinueToUse` does. How near a villager attack must happen to provoke it is still 20 (`ProvokeRadius`): it stands in for the village, which the pack does not give as a number.
- **Removed:**
  - the seven `MovePerTick` constants of the walking species;
  - the skeleton's `MinimumRange`, `RetreatBelowRange` and `ApproachAboveRange`;
  - the golem's `DetectionDistance`, `AdvanceTowardTarget` and `IsTargetValid`;
  - the creeper's `AdvanceTowardTarget`.

  The melee reach no longer decides where a chase stops.
- **The `mobs.json` note and its manifest `source`** name `movement`, `follow_range` and the goal's `speed_multiplier`, and say that which goal moves each species is Zenith's rule.

**Why:** A mob's speed, how far it follows and where a skeleton stands are BDS's numbers. As data, `refresh --check` verifies them, and a species' walk changes by editing its row. One chase replaces four copies. Porting Falcon's goals rather than their outline brings the follow range, the ranged goal's sight time and the shot's minimum radius with them.

**Invariants:**
- `MovementFromPackTests`:
  - the seven profiles are the pack's, and the enderman, the fish and the bat have none; the skeleton's `rangeMin` is 0 and its `inSightTicks` 20;
  - the walk step per unit of speed is 0.6196, from a kept motion of 0.71457;
  - a zombie chases 0.1425 a tick, from its data's 0.23, and a creeper 0.2 × 1.25 × 0.6196;
  - a zombie stops 0.6 from the player;
  - a zombie keeps a target 20 blocks away (within its range 25) but does not chase it (beyond its follow range 16);
  - a golem chases its attacker 40 blocks away;
  - a cow strolls 0.25 × 0.8 × 0.6196 a tick.
- `SkeletonSystemTests`:
  - a player 3 blocks away is not backed away from: it is followed;
  - a player 15.5 blocks away is followed;
  - a player 7 blocks away is followed for 19 ticks, then held while the skeleton faces it.
- Running `pack-tables` twice gives byte-identical files, and `manifest` records them.

**Behaviour changes:**
- **Speeds:** every walking species moves faster.
  - zombie: 0.08 → 0.1425;
  - spider: 0.11 → 0.1859;
  - creeper: 0.08 → 0.1549;
  - golem: 0.07 → 0.1549;
  - skeleton: 0.07 → 0.1549;
  - cow: 0.05 → 0.1239;
  - villager: 0.04 → 0.1859.
- **Melee chase:**
  - Chasers walk until their bodies touch the player, not to their reach: 0.6 apart for the zombie, the creeper and the skeleton, 1.0 for the spider and the golem (width 1.4).
  - They chase only within their follow range, 16 for the zombie, spider and creeper. A zombie still chooses targets up to 35 and keeps them up to 25 (ADR §228), but walks toward one only within 16.
  - The creeper and the golem now side-step obstacles like the others.
- **Skeleton:**
  - It no longer backs away: its pack minimum radius is 0.
  - It walks toward a target it has seen for less than a second, or one beyond 15 blocks. It stands still facing a target within 15 that it has seen for a second.
  - It can shoot at any distance up to 15, where before not under 5.
- **Golem:** it keeps a target within 64 blocks in 3D, where before it was 20 horizontally.
- **Test changes:** the three keep-distance tests in `SkeletonSystemTests` assumed the hand-set 5/10 band. Each is rewritten to the ported rule, with a comment citing this record, and keeps its intent: what the skeleton does with a near, a far and a mid-range target. No other existing test needed a change.

**Non-goals:**
- **Momentum, acceleration and block friction.** Zenith walks the settled mean step from the first tick, on every block. Falcon's cycle on ice or soul sand, and the ramp from rest, need the motion physics Zenith does not have (mobs move kinematically, `GroundMobMovement`).
- **Pathfinding.** Falcon paths with `navigation.walk`'s options (avoid water, doors, partial paths). Zenith keeps the straight step with side-steps.
- **The push between bodies.** Zenith has no actor push, so the chaser stops at contact instead of being pushed there.
- **The baby zombie (0.35).** Zenith has no baby zombie, so no row names `minecraft:zombie_baby`.
- **The enderman's walk (0.3 calm, 0.45 angry), the fish and the bat.** The enderman only teleports in Zenith. Swimming and flying use Falcon's other control (`_steerTowards`), not this walk.
- **`random_stroll`'s own rules** (`xz_dist`, `interval`). The cow and the villager keep their wander, at the pack's speed.
- **Other speeds of the same species:** `panic`, `avoid_mob_type` walk and sprint, `flee_sun`, `follow_parent` and `move_towards_target`. Zenith has none of those behaviours yet.
- **The creeper's fuse distances** (3 and 7, where `behavior.swell` says 2.5 and 6), **melee reach and cooldown.** These are attacks, 10d-3.
- **The golem's provocation radius.** It stays Zenith's stand-in for the village, as above.

**Deferred:** None.

**Verification:** `build/check.sh --full`; `pack-tables` run twice gives byte-identical files.

**Status (December 2026):** Shipped. `tools/bedrock-data/Commands/PackTablesCommand.cs`, `data/{mobs,manifest}.json`, `Ecs/SkeletonState.cs`, `Gameplay/Entities/{MobChase,GroundMobBody,GroundMobMovement,MobCore,MobDefinition,ZombieSystem,SpiderSystem,CreeperSystem,SkeletonSystem,GolemSystem,CowSystem,VillagerSystem}.cs`, `zenith.Tests/{MovementFromPackTests,SkeletonSystemTests}.cs`.
