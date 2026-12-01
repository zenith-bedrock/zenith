# ADR §216 — A mob's reach and range are 3D, and a mob needs sight to pick a target and to hit it

> Part of the [decision log](README.md). Code and docs cite this record as `ADR §216`. Phase 9d of `plans/fidelity-2026-11-30.md`.

**Context:** The phase 9 audit found, and the code confirmed, that mob melee reach and targeting measured only the horizontal distance and never checked sight:
- a zombie could hit a player standing on a six-block pillar above it, or under the floor;
- zombies, spiders, creepers and skeletons picked the nearest player through any wall.

In the BDS pack, these four species pick targets with `nearest_attackable_target` and `must_see: true`.

**Choice:**
- **Distances are 3D**, feet to feet, for detection range (`GroundMobBody.IsTargetValid`, `DistanceSquared`) and for the creeper's fuse.
- **Melee reach is measured from the attacker's centre to the player's body** (a 0.6 × 1.8 box). A hit also needs sight from the attacker's eyes to the player's eyes (`MobCore.TryMeleeAttack`).
- **A new target must be in sight** (`GroundMobBody.FindNearestVisible`). This applies to zombies, spiders, creepers and skeletons; a skeleton re-picks every tick, so it never aims at what it cannot see.
- **A target already chased is kept while it stays in range.**
- **Sight is walked cell by cell** (`LineOfSight.IsClear`, a voxel traversal), so a one-block wall is never stepped over. Every crossed cell except the two end cells must let a body through (`Blocks.BlocksMovement`). A column that is not resident blocks sight, as it blocks movement (it reads as the unknown edge).
- **Eyes are 0.85 of the pack collision box height** (`MobCore.EyeHeight`).

**Why:** Vanilla mobs reach in 3D and do not see through walls. Measuring to the player's body rather than the feet is what makes the reach mean the same thing whether the player stands level, on a slab or in a hole.

**Invariants:**
- `MobSightAndReachTests`:
  - a clear line is clear, and one solid cell blocks it;
  - the unknown beyond resident columns blocks sight;
  - a zombie does not pick a player behind a wall;
  - a zombie cannot hit a player six blocks above it.
- The mob tests now make their columns resident (`IntentTestFixture.OpenField`).
- The zombie side-step test lets the zombie see its target before the wall goes up.

**Non-goals:**
- **Forgetting an unseen target.** BDS forgets a target unseen for `must_see_forget_duration` (3 s by default); Zenith keeps a chased target while it is in range. That needs a per-mob unseen timer.
- **See-through blocks.** Glass and leaves block sight here, because sight uses body collision.
- **Other species.** The golem (provoked) and the enderman (aggravated) choose targets their own way and keep it; their melee reach and sight now go through the same `MobCore` check.

**Deferred:** None.

**Verification:** Full suite.

**Status (December 2026):** Shipped. `Gameplay/Entities/{LineOfSight,GroundMobBody,MobCore,ZombieSystem,SpiderSystem,CreeperSystem,SkeletonSystem}.cs`, `zenith.Tests/{MobSightAndReachTests,IntentTestFixture,ZombieSystemTests,SpiderSystemTests,CreeperSystemTests,SkeletonSystemTests,MeleeAttackTests,ExplosionTests}.cs`.
