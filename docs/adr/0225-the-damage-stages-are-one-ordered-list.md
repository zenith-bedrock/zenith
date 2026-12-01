# ADR §225 — The damage stages are one ordered list for players and mobs

> Part of the [decision log](README.md). Code and docs cite this record as `ADR §225`. Phase 10c of `plans/architecture-2026-12-01.md`.

**Context:** A hit's stages lived in two places:
- `PlayerDamage.ApplyCore` ran them in line: the Creative gate, difficulty, fire immunity, armour, Resistance and, since ADR §222, the totem.
- `DamageDispatch.Apply` ran a mob's fire immunity and Resistance through two helpers.

Each new rule was another branch in one of them. The shield, enchantments and later rules would grow both. Their order was only readable by reading the code.

**Choice:**
- **`DamageStages.All` is the pipeline: one ordered list of `DamageStageDefinition`s.** Each has a name in the breakdown, the bodies it runs for (player, mob or both) and one decision on the amount: go on, skip (it does not apply, so the breakdown does not name it), refuse, or save the player (the totem). The order:
  1. gate (player);
  2. difficulty (player);
  3. fire immunity (both);
  4. armour (player);
  5. Resistance (both);
  6. totem (player).
- **`DamageStages.Run(hit, amount, breakdown)`** runs the stages that apply to the body, in order, until one ends the hit.
  - `PlayerDamage.ApplyCore` and `DamageDispatch.Apply` both call it, then apply what is left to health as before.
  - The old helpers in `DamagePipeline` are gone; its breakdown types stay.
- **Behaviour is unchanged.** Every existing damage test passes as it was, including the breakdown's stage list. Skipping keeps a stage that does not apply out of the breakdown, as before.

**Why:** A rule's place in the order is a decision, and it should be visible in one list, the same for every body. Adding a rule should mean adding an entry, not editing two functions. The shield is the next entry, and the reason for doing this now.

**Invariants:**
- `DamageStagesTests`:
  - the order and bodies of the six stages;
  - a mob's hit runs only the shared stages;
  - a refusal ends the hit at its stage.
- The 315 existing damage, body, totem, difficulty, armour, effect and mob tests pass unchanged.

**Non-goals:**
- **This step adds no rule.** Player melee on mobs going through `DamageDispatch.Apply` and the shield are the next steps of 10c.
- **Absorption and the health change** stay with each owner. A player's absorption is recorded after the stages, as before.

**Deferred:** None.

**Verification:** `build/check.ps1 -Full`.

**Status (December 2026):** Shipped. `Gameplay/Survival/{DamageStages,DamagePipeline,PlayerDamage}.cs`, `Gameplay/Entities/DamageDispatch.cs`, `zenith.Tests/DamageStagesTests.cs`.
