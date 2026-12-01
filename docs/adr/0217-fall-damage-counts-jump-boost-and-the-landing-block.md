# ADR §217 — Fall damage counts Jump Boost and the block landed on

> Part of the [decision log](README.md). Code and docs cite this record as `ADR §217`. Phase 9d of `plans/fidelity-2026-11-30.md`.

**Context:** The phase 9 audit found, and the code confirmed, that a landing hurt `ceil(fall − 3)` whatever the player had or landed on. Jump Boost gave no protection, and hay bales, honey blocks, beds and slime blocks did not soften a fall. In vanilla:
- each Jump Boost level adds one safe block;
- slime takes the whole fall, hay and honey four fifths of it, and a bed half.

**Choice:**
- **`FallDamage.Of(fall, jumpBoost, landingBlock)` = `ceil((fall − 3 − jumpBoost) × share)`.** The share is 0 for slime, 0.2 for a hay bale or a honey block, 0.5 for a bed, and 1 otherwise.
- **The share scales the distance before rounding, as vanilla rounds.**
- **The landing block is the one under the feet**, the same cell that already decides farmland trampling.

**Why:** These are the rules a player relies on to survive a drop, and they are the same in both editions.

**Invariants:** `FallDamageRulesTests` covers:
- the safe distance and rounding up;
- Jump Boost;
- hay, honey, bed and slime;
- an ordinary block.

`FallDamageTests` (ADR §96) still passes unchanged.

**Non-goals:**
- **Sneaking on slime.** Sneaking cancels the slime's protection in Java; whether Bedrock does is not known here, so slime always protects.
- **Other landing effects.** Pointed dripstone's extra damage and the cobweb and water-bucket clutches are not modelled; water and powder snow already end a fall.
- **Armour and effect formulas.** The audit's other 9d-2 claims (armour toughness, Strength and Weakness as multipliers) are not confirmed for Bedrock. BDS keeps those numbers in its executable, not its data, so they need a measurement on a local BDS before anything changes.

**Deferred:** None.

**Verification:** Full suite.

**Status (December 2026):** Shipped. `Gameplay/Survival/{FallDamage,MovementSystem}.cs`, `zenith.Tests/FallDamageRulesTests.cs`.
