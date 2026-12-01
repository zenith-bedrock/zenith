# ADR §224 — Projectile and ranged-attack numbers are pack data

> Part of the [decision log](README.md). Code and docs cite this record as `ADR §224`. Phase 10b of `plans/architecture-2026-12-01.md`.

**Context:** ADR §221 brought projectiles and the skeleton's shot to the BDS pack's values, but by copying them into C#:
- `ProjectileConfig` held each projectile's power, gravity, inertia, angle offset and uncertainty;
- `SkeletonSystem` held the `attack_interval` (60 ticks, 40 on Hard) and the `attack_range` (15).

The data manifest exists so that every pack-derived number is regenerated from BDS and checked by `bedrock-data refresh --check` (ADR §185, §187). Numbers in code escape that check: a BDS update that changed them would drift silently.

**Choice:**
- **`bedrock-data pack-tables` writes `data/projectiles.json`.**
  - Zenith decides which projectiles exist and which form each launches: the arrow is the `minecraft:mob_arrow` form.
  - From each entity's `minecraft:projectile`, the tool copies power, gravity, inertia, liquid inertia, angle offset and the uncertainty pair.
  - When a field is absent it uses the definition loader's defaults (power 1.3, gravity 0.05, inertia 0.99, liquid inertia 0.6, the rest 0, as Falcon's `ProjectileComponent`).
- **The same command fills a ranged species' `rangedAttack`** in `mobs.json` from `minecraft:behavior.ranged_attack`: the interval as ticks and the range. It reads both the default form and the Hard form. The row names the Hard component group (`hardGroup`), which is Zenith's choice.
- **The runtime reads them.**
  - `ProjectileFlights` loads `projectiles.json`, and `ProjectileConfig` builds each projectile's flight from it.
  - `MobDefinition.Ranged` is a `RangedAttackProfile`. It picks the interval as Falcon's `RangedAttackGoal` does: lerped by the target's distance over the range, then floored.
  - `ProjectileSystem.GravityPerTick` and the skeleton's interval and range constants are gone.
- **The manifest lists `projectiles.json` with its source.** The `mobs.json` source now names `collision_box`, `breathable` and `behavior.ranged_attack`.

**Why:** A number that BDS defines belongs in the data that `refresh --check` verifies, not in code that only a reader can audit.

**Invariants:**
- `ProjectileValuesFromPackTests`:
  - the configs carry the data's values;
  - the skeleton's profile is 60/60, 40/40 and 15, and Zombie has none;
  - the interval lerps by distance.
- Running `pack-tables` again reproduces both files byte for byte, so `refresh --check` catches any edit or BDS change.
- The behaviour is unchanged: every value equals what ADR §221 had in code.

**Non-goals:**
- **The arrow's damage.** The pack gives the arrow `impact_damage` 0..0 with `power_multiplier` 2.0, a damage computed from speed. Zenith keeps its 1–4 (5 on Hard) roll (`ProjectileSystem.RollDamage`), which belongs with the bow.
- **The skeleton's movement and detection.** Its `DetectionDistance` and keep-distance numbers move with the other behaviour components in 10d.

**Deferred:** None.

**Verification:** `build/check.ps1 -Full`.

**Status (December 2026):** Shipped. `tools/bedrock-data/Commands/PackTablesCommand.cs`, `data/{projectiles,mobs,manifest}.json`, `zenith.csproj`, `Gameplay/Entities/{ProjectileFlights,ProjectileConfig,ProjectileSystem,MobDefinition,SkeletonSystem}.cs`, `zenith.Tests/{ProjectileValuesFromPackTests,SkeletonSystemTests}.cs`.
