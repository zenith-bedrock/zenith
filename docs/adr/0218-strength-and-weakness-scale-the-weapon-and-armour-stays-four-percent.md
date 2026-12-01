# ADR §218 — Strength and Weakness scale the weapon's damage, and armour stays at 4% a point

> Part of the [decision log](README.md). Code and docs cite this record as `ADR §218`. Phase 9d of `plans/fidelity-2026-11-30.md`.

**Context:** The phase 9 audit made two claims about combat numbers. BDS keeps both in its executable, not its data, so they were checked against Falcon, the BDS reimplementation Zenith already uses as its protocol reference (ADR §209).
- **Strength and Weakness.** The audit said they were flat in Zenith (+3 and −4 a level, from `data/effects.json`) and should multiply. Falcon's `ServerPlayer::_applyAttackerModifiers` adds `base × 0.3 × level` for Strength and takes `base × 0.2 × level` for Weakness, never below zero. Here `base` is the weapon's own damage. **Confirmed.**
- **Armour.** The audit said armour should use toughness. Falcon's `ArmorProtection::apply` reduces by 4% a point, capped at 80%, and reads no toughness: toughness is carried on items but unused. **Not confirmed:** Zenith's `ArmorMitigation` already matches Falcon.
- **Critical hits.** Falcon's `_isCriticalHit` also refuses a critical under Blindness. Zenith did not check it.

**Choice:**
- **Strength and Weakness are `multiply_base` modifiers on `minecraft:attack_damage`** (+0.3 and −0.2 a level, in `data/effects.json`). `EffectRules.MeleeMultiplier` is the attribute's value as a share of its base, never below zero. `PlayerMeleeDamage.Resolve` = weapon damage × that share × the critical bonus, so the effects scale the weapon as Falcon does.
- **Armour is unchanged** (4% a point, capped at 80%), now with the evidence recorded here.
- **Blindness prevents a critical hit.**

**Why:** The base follows BDS. Where BDS's numbers are compiled in, Falcon is the closest evidence available. A claim it does not support, like armour toughness, changes nothing.

**Invariants:**
- `EffectRulesTests.Strength_and_weakness_scale_the_weapons_damage_but_never_below_nothing`:
  - Strength II gives ×1.6, and a diamond sword hits 12.8;
  - Weakness I gives ×0.8;
  - Weakness VI gives 0.
- `BodyTests.Strength_and_weakness_are_modifiers_on_the_attack_attribute`: the modifier is the per-level share.
- The data manifest records the new `effects.json` hash.

**Non-goals:**
- **Mobs with Strength.** Mob melee rolls its pack damage, and a mob given Strength is not scaled. Falcon's rule shown here is the player's.
- **Which causes bypass armour.** Falcon's bypass list is keyed by death message and differs from Zenith's (magic, starvation, wither and freezing). Whether Falcon routes effect damage through armour at all is not clear from that file, so the list is unchanged.
- **Other critical-hit rules.** Falcon also refuses a critical while flying, swimming or gliding; Zenith has no gliding and treats water as no critical already.

**Deferred:** None.

**Verification:** Full suite.

**Status (December 2026):** Shipped. `data/effects.json`, `data/manifest.json`, `Gameplay/Survival/{EffectRules,PlayerMeleeDamage}.cs`, `zenith.Tests/{EffectRulesTests,BodyTests}.cs`.
