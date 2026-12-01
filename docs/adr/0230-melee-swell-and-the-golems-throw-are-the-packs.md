# ADR §230 — Melee, the creeper's swell and the golem's throw are the pack's

> Part of the [decision log](README.md). Code and docs cite this record as `ADR §230`. Phase 10d-3 of `plans/architecture-2026-12-01.md`.

**Context:** After ADR §229, the attacks were still set by hand in code and data:
- `mobs.json`'s `melee` had a hand-set `reach` (2.25 for the zombie, spider and enderman, 2.5 for the golem) and `cooldownTicks` 20, and `MobCore.TryMeleeAttack` measured the reach from the attacker's centre to the player's body, with sight and no view cone. The first hit landed on the tick the mob came in reach.
- The creeper fused within 3 blocks, defused beyond 7, reset its fuse on defusing, fused without sight, and had its fuse (30 ticks) and blast powers (3, 6) as constants.
- The iron golem enraged at half health and slammed every player within 4 blocks for 8 every 5 s. None of that is in the pack.
- Seven species systems kept an unused `SpawnDistance` constant.

In the BDS pack:
- **The zombie, spider, enderman and golem attack with `minecraft:behavior.melee_box_attack`**, in the zombie's and golem's components, the spider's `minecraft:spider_angry` and the enderman's `minecraft:enderman_angry`. None sets `cooldown_time`, `horizontal_reach` or `melee_fov`. Damage is `minecraft:attack`: 3, 2, 7, and 7..21 for the golem.
- **The creeper** has `minecraft:behavior.swell` with `start_distance` 2.5 and `stop_distance` 6. Its `minecraft:exploding` group's `minecraft:explode` has `fuse_length` 1.5 and `power` 3, and `minecraft:charged_exploding`'s has power 6. It also has `behavior.melee_attack` (priority 4) under the swell (priority 2).
- **The iron golem** has `minecraft:apply_knockback_rules` with one preset: `horizontal_power` 0.52, `vertical_power` 0.39, `vertical_velocity_cap` 0.8.
- **The spider**'s `minecraft:spider_angry` also has `behavior.leap_at_target` (priority 4, `yd` 0.4) under its `melee_box_attack` (priority 3).

Falcon runs these as follows:
- **`MeleeBoxAttackGoal`** (built by `BehaviorGoals` with `cooldown_time` × 20 rounded, 1 s by default, `horizontal_reach` 0.8 and `melee_fov` 90 by default):
  - *Reach:* the attacker's box grown by `horizontal_reach` sideways, not upward, overlaps the target's box, strictly on every face.
  - *Cooldown:* a counter that starts at the cooldown when the goal is made, counts down by one each tick the goal runs and is ready at zero. A hit attempt restarts it.
  - *Can hit:* the attacker's eyes inside the target's box, or the target in sight and the centre of its box within `melee_fov` degrees of where the attacker looks.
  - *Look:* the goal sets the look at the target every tick.
- **`SwellGoal` and `CreeperActor::tick`:**
  - The goal runs while the swell count is above zero or the target is in start range. It stops the navigation.
  - Each tick, the count goes up with a target in stop range and in sight, down otherwise; it never goes below zero.
  - The fuse shows lit while the count is above zero, and the creeper explodes when the count reaches the maximum.
  - Falcon hardcodes Java's 3 and 7 for the ranges, and 30 for the maximum.
- **`KnockbackRules::select`:** the first matching preset replaces the usual 0.3 melee knockback. `Actor::knockBack` gives the vertical power, at most the cap.
- **`GoalSelector`:** a running goal of equal or higher priority (lower number) that shares a control flag keeps a lower one from starting.

**Choice:**
- **`bedrock-data pack-tables` writes the melee row from the pack.** Zenith decides which species attack and which goal and group: `goal` is `minecraft:behavior.melee_box_attack` and `group` is the spider's and enderman's `angry` group. The tool writes:
  - `damage` (and `damageMax`) from `minecraft:attack` in the merged components;
  - `cooldownTicks`, `horizontalReach` and `fieldOfView` from the goal, with Falcon's defaults.

  A row naming another goal fails the run. The hand-set `reach` and `cooldownTicks` are gone.
- **`MeleeProfile` is `(Damage, HorizontalReach, CooldownTicks, FieldOfView, DamageMax)`.**
- **`MobCore.TryMeleeAttack` is `MeleeBoxAttackGoal::_tryAttack`.** It is called once a tick while the attack goal runs:
  - the reach box (`InMeleeReach`) and the per-mob counter (`MeleeCooldown.TicksLeft`, full at spawn) are Falcon's;
  - the view cone is measured on the yaw. Zenith's mobs have no pitch, and the goal's look control keeps the head level with the target, so the yaw's angle is the angle.

  `IsMeleeReady` and `DelayMelee` are gone.
- **`MobChase.Melee` returns whether the goal runs** (the target within the follow range). It then turns the mob to the target, and the zombie, spider and golem call `TryMeleeAttack`.
- **The enderman** hits when the reach box overlaps the player. Its aggravated teleport toward the player keeps its own one-second cooldown (`EndermanState.NextAggroTeleportTick`), no longer borrowed from the melee cooldown.
- **`swell` in the creeper's row:** `startDistance` 2.5, `stopDistance` 6, `fuseTicks` 30 (`fuse_length` × 20), `power` 3 and `chargedPower` 6 from the two exploding groups.
  - `CreeperSystem.Think` runs Falcon's swell goal on these numbers, with sight (`GroundMobBody.CanSee`).
  - While the goal runs, the creeper stands and looks at its target. Otherwise its `melee_attack` chase moves it (ADR §229).
  - `CreeperState.Swell` is the count; `IsFusing` is what clients were told (count above zero). The fuse, ignite, defuse and power constants are gone.
  - The pack's ranges are used rather than Falcon's hardcoded Java ones, because BDS reads them from `behavior.swell`.
- **`knockbackRules` in the golem's row:** the first preset of `minecraft:apply_knockback_rules`. A preset with a filter or a water check fails the run.
  - `PlayerDamage.ApplyCore` takes an optional `PlayerKnockback`, defaulting to the existing push. `MobCore` passes the species' preset: 0.52 horizontal, and 0.39 upward (the vertical power, under the 0.8 cap).
- **The golem's enrage and slam are removed**, with `GolemState.IsEnraged`, `NextSlamTick` and `SlamCount`. They were Zenith inventions, and nothing in the pack does them. Its attack is the pack's: `melee_box_attack` with its throw.
- **The unused `SpawnDistance` constants are removed** from the seven species systems.
- **The `mobs.json` note and its manifest `source`** describe the melee, `knockbackRules` and `swell` fields.

**Why:** The reach, cooldown, view cone, fuse ranges and the golem's throw are BDS's numbers and rules. As pack data, `refresh --check` verifies them. Porting Falcon's goals brings the box reach, the countdown and the sight-bound fuse with them, where the old code had hand-tuned stand-ins.

**Invariants:**
- `MeleeAttackTests`:
  - the four melee profiles are the pack's, and the cow and the creeper have none;
  - the reach is the zombie's box grown 0.8 sideways: in reach at 1.39 on either axis or both, out at 1.41, and out with the player on its head;
  - a player outside the 90° cone is not hit until the mob turns;
  - a zombie's first hit lands on the goal's 20th tick, and the next 20 ticks later;
  - an enderman hits on the 20th tick.
- `CreeperSystemTests`:
  - the swell profile is the pack's;
  - the fuse starts under 2.5, keeps counting up to 6 away, and explodes on the 30th tick;
  - with the target out of sight, the count runs down while the creeper keeps the target;
  - a target that leaves the stop range puts a one-tick fuse out at once.
- `GolemSystemTests`: a golem's hit throws the player 0.52 sideways and 0.39 up.
- Running `pack-tables` twice gives byte-identical files, and `manifest` records them.

**Behaviour changes:**
- **Melee:**
  - the reach is a box: a zombie hits a player whose body is within 0.8 of its own, about 1.4 between centres, where before it was 2.25 from its centre to the player's body;
  - the first hit comes 20 ticks after the mob starts chasing, not on the tick it reaches the player;
  - a mob must face its target within 90°;
  - a hit the player's hurt cooldown refuses still restarts the mob's cooldown, as in Falcon.
- **Creeper:** it fuses under 2.5 and keeps fusing up to 6 (was 3 and 7), only with sight. Its fuse counts down instead of resetting, and it stands still while the fuse has any count.
- **Iron golem:** no enrage and no slam; its hit throws the player.
- **Enderman:** it hits within the box reach (about 1.4), and teleports toward the player when out of it.
- **Test changes:** tests that expected a mob's hit on the first tick tick the goal through its 20-tick cooldown first, and the creeper's fuse test counts ticks, not clock time. Each carries a comment citing this record, and none changed intent. The golem's slam test is replaced by its throw test. The zombie's no-projection test sets the zombie facing its target, because the goal now looks at the target every tick. The enderman's aggravated teleport lands where the bodies touch (half both widths), inside its box reach, where before it landed 2 blocks out, just beyond its old reach.

**Non-goals:**
- **The spider's leap.** Its `leap_at_target` (priority 4) is under `melee_box_attack` (priority 3), which runs whenever a target is within the follow range, and both need the move control. Falcon's selector therefore never starts the leap, so there is nothing to port.
- **The creeper's melee.** Its `melee_attack` (priority 4) could hit only within √2.5 ≈ 1.58 blocks, always inside the swell's start range. The swell (priority 2) holds the move control there, so the creeper never hits. It has no `melee` row.
- **`melee_attack`'s own reach** (Falcon's `MELEE_ATTACK_RANGE_SQUARED` 2.5). No species attacks with that goal, so only `melee_box_attack` is read.
- **`attack_once`, `track_target`, `random_stop_interval`, `can_spread_on_fire`, `require_complete_path`, `on_attack`.** None changes how the four species hit a player today. `require_complete_path` waits for navigation (ADR §231). `can_spread_on_fire` needs a burning attacker to set its target alight, which mob burning does not reach yet.
- **The usual melee knockback** for species without `apply_knockback_rules` stays the existing 0.4 push, which is a player-damage rule (Falcon's is 0.3 with the player's own vertical limit). Changing it for every hit is a separate change.
- **The flint-and-steel ignition and the fuse sound.** Zenith has neither the creeper's interaction nor the `fuse` named sound.
- **Pitch.** Zenith's mobs turn only by yaw, so the view cone ignores how far above or below the target is.

**Deferred:** None.

**Verification:** `build/check.sh --full`; `pack-tables` run twice gives byte-identical files.

**Status (December 2026):** Shipped. `tools/bedrock-data/Commands/PackTablesCommand.cs`, `data/{mobs,manifest}.json`, `Ecs/{Components,CreeperState,GolemState,EndermanState}.cs`, `Gameplay/Entities/{MobCore,MobDefinition,MobChase,GroundMobBody,ZombieSystem,SpiderSystem,CreeperSystem,GolemSystem,EndermanSystem}.cs` and the six other species' unused constants, `Gameplay/Survival/PlayerDamage.cs`, `zenith.Tests/{MeleeAttackTests,CreeperSystemTests,GolemSystemTests}.cs` and the tests that needed a first-tick hit.
