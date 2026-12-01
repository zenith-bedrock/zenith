# ADR §221 — Projectiles and the skeleton's shot take the pack's values

> Part of the [decision log](README.md). Code and docs cite this record as `ADR §221`. Phase 9d of `plans/fidelity-2026-11-30.md`.

**Context:** The phase 9 audit found, and the BDS pack (1.26.50 entities) confirmed, that Zenith's projectiles flew on invented numbers:
- **Power.** Arrows and snowballs launched at 0.5 blocks a tick. The pack's mob arrow (`minecraft:mob_arrow`) is 1.6 and the snowball 1.5; potions are 0.5 with `angle_offset` −20.
- **Drag and lift.** No projectile lost speed. Falcon's `ProjectileComponent` defaults `inertia` to 0.99 a tick, and `ProjectileSystem::dragAndFall` applies it before gravity. A player's throw also added an invented 0.1 upward kick.
- **The skeleton's shot.** It fired at 0.45 blocks a tick on a hand-solved arc, every 30 ticks, at any detected target. The pack's `behavior.ranged_attack` shoots every 3 s (2 s on Hard) within 15 blocks. Falcon's `MobShooter::shootAt` also:
  - aims from the eyes less the arrow's 0.1 offset at the target's middle;
  - takes the lower pitch whose arc reaches it (`aimPitch`, 45° up when none does);
  - spreads it by `0.0075 × max(uncertainty_base − difficulty × uncertainty_multiplier, 0)` (16 and 4 for the mob arrow);
  - spawns it a block ahead.

**Choice:**
- **`ProjectileConfig` carries the pack's values.**
  - Arrow (the mob arrow): power 1.6, gravity 0.05, uncertainty 16 and 4.
  - Snowball: power 1.5, gravity 0.03.
  - Splash and lingering potions: power 0.5, gravity 0.05, angle offset −20.
  - Every projectile has drag 0.01 (inertia 0.99).
- **A player's throw** goes along the look, with the angle offset added to the pitch, at the pack's power. The invented lift is gone.
- **The skeleton shoots as `MobShooter` does** (`SkeletonAim.Pitch`, `Direction`), every 60 ticks or 40 on Hard, only at targets within 15 blocks in 3D.

**Why:** These numbers decide whether a shot reaches and how a fight feels. They are the pack's, and Falcon shows how BDS uses them.

**Invariants:**
- `ProjectileValuesFromPackTests`:
  - the configs carry the pack's values;
  - the skeleton's pitch reaches the target on a drag-free arc at three distances and heights;
  - an unreachable target is shot at 45°.
- `SkeletonSystemTests`:
  - a second shot comes after the pack's interval;
  - a 10-block shot on the floor hits, with a fixed seed.
- `PotionsAndBrewingTests`: the bottle, thrown straight down, lands a block ahead (the angle offset) and douses the fire there.

**Non-goals:**
- **The player's arrow (power 3.0) and the bow's charge.** They belong to the bow, which does not exist yet (ADR §207).
- **Water inertia.** Zenith's projectiles pass through water (ADR §189), so the pack's `liquid_inertia` (0.6) is not used.
- **Drag in the aim.** `aimPitch` ignores drag, as Falcon's does, so very long shots fall slightly short, as in BDS.
- **`should_bounce` and sticking in the ground.** These belong to the bow work.

**Deferred:** None.

**Verification:** Full suite.

**Status (December 2026):** Shipped. `Gameplay/Entities/{ProjectileConfig,ProjectileSystem,SkeletonSystem,SkeletonAim}.cs`, `zenith.Tests/{ProjectileValuesFromPackTests,SkeletonSystemTests,PotionsAndBrewingTests}.cs`.
