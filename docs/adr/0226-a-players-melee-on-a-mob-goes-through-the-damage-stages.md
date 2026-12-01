# ADR §226 — A player's melee on a mob goes through the damage stages

> Part of the [decision log](README.md). Code and docs cite this record as `ADR §226`. Phase 10c of `plans/architecture-2026-12-01.md`.

**Context:** The phase 9 audit found that a player's melee on a mob skipped `DamageDispatch.Apply`.
- `MobCore.ApplyPlayerAttacks` handed the hit straight to the species' `TryApplyDamage`, so no damage stage ran.
- Every other road a mob is hurt by goes through the dispatch: projectiles, explosions, lightning and commands.
- So a mob's Resistance and fire immunity did not apply to the one hit players deal most. A zombie under Resistance V took a wooden axe's full 4.

**Choice:**
- **`DamageDispatch.Staged` is the one step every mob hit takes:** the stages that apply to a mob (ADR §225), then the species' own `TryApplyDamage` with what is left.
- **Both roads use it:** `DamageDispatch.Apply`, and `MobCore.ApplyPlayerAttacks` for a player's melee. The species still applies the hit itself, so its death, loot, knockback and sensors run as before.

**Why:** A rule belongs to the hit, not to the road it came by. With ADR §225's single list, the only remaining hole was this road.

**Invariants:**
- `ZombieSystemTests.A_players_melee_goes_through_the_damage_stages`: a zombie under Resistance V takes nothing from a player's axe.
- The 280 mob, melee and damage tests pass unchanged.

**Non-goals:** None.

**Deferred:** None.

**Verification:** `build/check.ps1 -Full`.

**Status (December 2026):** Shipped. `Gameplay/Entities/{DamageDispatch,MobCore}.cs`, `zenith.Tests/ZombieSystemTests.cs`.
