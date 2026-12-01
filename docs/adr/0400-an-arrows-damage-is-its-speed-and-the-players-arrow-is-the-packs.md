# ADR §400 — An arrow's damage is its speed, and the player's arrow is the pack's

> Part of the [decision log](README.md). Code and docs cite this record as `ADR §400`. Step 1 of the mechanics work (bow and crossbow),
> continuing 9d of `plans/fidelity-2026-11-30.md`.

**Context:** ADR §224 left the arrow's damage as a non-goal: Zenith rolled 1 to 4 (5 on Hard) per hit, numbers from an older pack's
`hard_arrow` group that the BDS 1.26.63.1 pack no longer has. The pack's `minecraft:arrow` says, in every form:
- `impact_damage` with `damage` 0..0 and `power_multiplier` 2.0, `ceil_pre_critical_damage` true: the damage comes from the arrow's speed.
- Falcon's `computeProjectileDamage` reads it so: `ceil(speed × power_multiplier)` when no fixed damage is set, then a critical shot adds
  a random `0..damage/2+1`.
- The forms a player launches are their own groups: `minecraft:player_arrow` (power 3.0, uncertainty 1) and
  `minecraft:player_crossbow_arrow` (power 3.15). The bow and crossbow need them as data.

**Choice:**
- **`bedrock-data pack-tables` writes the arrow's hit into `projectiles.json`**: `powerMultiplier`, `damageMin` and `damageMax` from
  `impact_damage`, and `stickShakeTime` from `stick_in_ground` (for an arrow that sticks where it lands), for every row whose `on_hit` has them.
- **Two new rows**, `PlayerArrow` (`minecraft:player_arrow`) and `CrossbowArrow` (`minecraft:player_crossbow_arrow`). Which forms exist
  is Zenith's choice, as the mob arrow's was (ADR §224).
- **`SpeedImpact`** replaces `ImpactDamageRange`: a projectile's damage is `ceil(speed × powerMultiplier)` at the hit, rolled in the range
  instead when the pack gives a non-empty one, plus the critical bonus when the shot is critical (`ProjectileConfig.Critical`, set by a
  fully drawn bow and by a crossbow).
- **The mob arrow follows the same rule.** A skeleton's arrow leaves at 1.6 blocks a tick, so it deals 4 at point blank and less as drag
  slows it; the old roll and `ProjectileSystem.RollDamage` are gone.

**Why:** The number is the pack's and the formula is BDS's as Falcon implements it; the roll was neither. Reading the speed also makes
the bow's Power enchantment and its draw scale the damage the way they do in vanilla, with no extra rule.

**Invariants:**
- `ProjectileSystemTests`: the damage is `ceil(speed × 2)` at three speeds; a critical shot adds 0 to `damage/2+1` and nothing else.
- `ProjectileValuesFromPackTests`: the player and crossbow arrows carry the pack's power, uncertainty and impact; the mob arrow's flight is
  unchanged.
- Running `pack-tables` again reproduces `projectiles.json` byte for byte (`refresh --check`).

**Non-goals:**
- **The mob arrow's `difficulty_randomization: multiplicative`.** The pack names it but not its formula; Falcon does not implement it and
  no capture shows it. Zenith's mob arrow is not randomized by difficulty until a capture of skeleton hits at each difficulty exists.
- **The critical particle trail** (the arrow's `CRITICAL` actor flag) is cosmetic and not sent.

**Deferred:** None.

**Verification:** `build/check.sh --full`.

**Status (December 2026):** Shipped. `tools/bedrock-data/Commands/PackTablesCommand.cs`, `data/{projectiles,manifest}.json`,
`Gameplay/Entities/{ProjectileFlights,ProjectileConfig,ProjectileSystem}.cs`,
`zenith.Tests/{ProjectileSystemTests,ProjectileValuesFromPackTests,DifficultyTests}.cs`.
