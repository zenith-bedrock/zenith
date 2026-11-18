# ADR §181 — An opt-in horizontal movement allowance

> Part of the [decision log](README.md). Code and docs cite this record as `ADR §181`. Written after the fact (plan 005 phase I, `3a9c234`) by plan 006 step 0.

**Context:** Movement is client-authoritative (§153 gates movement only around teleports), so a modified client can move at any speed. A server-side bound must not punish legitimate play: Speed II, ice, swimming, knockback, coalesced input ticks.

**Choice:**
- `MovementAllowance.MaxHorizontalStep` computes a per-tick horizontal budget from the `minecraft:movement` attribute (§174, so Speed and Slowness count), sprint, sneak, airborne momentum, the walking surface (`BlockFamily.Surface`, decided once per family), fluids, the post-hit window and the input-tick delta, times a configured tolerance.
- `MovementSystem` applies it only when the `movement:` allowance is enabled in `zenith.yml` (off by default). It logs early strikes, forgives isolated spikes, and after `strikes-before-correction` rubber-bands to the pre-burst anchor with a teleport that carries the anchor's on-ground flag.

**Why:** PocketMine and Dragonfly do not bound speed server-side beyond teleports, and BDS's server-authoritative movement replays full physics, which Zenith does not have. A conservative, opt-in budget catches gross speed hacks without a physics engine.

**Invariants:** Off by default; `MovementAllowanceTests` covers Speed II, ice, swimming, knockback and the correction.

**Non-goals:** Full server-authoritative movement; anti-cheat beyond speed.

**Deferred:** Vertical movement is not bounded (fly or hover passes); bounding it needs jump, knockback and fall modelling. Trigger: a real report of vertical abuse.

**Verification:** `MovementAllowanceTests`. Never measured against a real client, so the default tolerance is a guess.

**Status (November 2026):** Shipped, opt-in. `Gameplay/Survival/{MovementAllowance,MovementSystem}.cs`, `movement:` in `zenith.yml` and `schemas/zenith.schema.json`.
