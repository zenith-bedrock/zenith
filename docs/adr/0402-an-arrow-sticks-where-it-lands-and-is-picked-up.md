# ADR §402 — An arrow sticks where it lands and is picked up

> Part of the [decision log](README.md). Code and docs cite this record as `ADR §402`. Step 1 of the mechanics work (bow and crossbow).

**Context:** With the bow (ADR §401), an arrow that missed vanished on the block it struck, so every miss cost an arrow. The pack's arrow has
`on_hit.stick_in_ground` with `shake_time` 0.35 s, and Falcon's `plantProjectile` and `tickPlantedProjectile` show what BDS does with it:
- the arrow stops where it struck, loses its critical state and quivers (`ActorEvent` 39 with the shake time in ticks, 7);
- it falls again when its block no longer holds it, and is removed after 1200 ticks;
- a player whose box, grown by 1 sideways and 0.5 up and down, holds it picks it up (`TakeItemActor`): a Creative player takes any stuck
  arrow and gets nothing; anyone else gets the arrow that was shot, unless it was a Creative shooter's or gives nothing (a mob's).

**Choice:**
- **`ProjectileConfig.StickShakeTicks`** comes from the pack's `stickShakeTime` (ADR §400). A projectile with it that hits a block is
  planted instead of removed, after the block-hit handlers and the hit callback have run as before.
- **`ProjectileState` records the stuck block and the ticks stuck.** A stuck projectile skips flight and is ticked by
  `ProjectileSystem.TickStuck`: Falcon's release, lifetime and pickup, in that order.
- **What a pickup gives is on the shot:** `ProjectileConfig.Pickup` (the arrow, one, with its aux, so a tipped arrow comes back tipped) and
  `PickupCreativeOnly`. The bow sets both; a mob's arrow sets neither.
- **`IEntityChannel.SendArrowShake`** sends the quiver; the pickup reuses `SendTakeItemActor`.

**Why:** Each rule and number is Falcon's reading of BDS. The pickup belongs to the projectile, not to the floor-drop store (ADR §26):
the arrow is an actor the client already shows, and BDS picks it up as that actor.

**Invariants:** `StuckArrowTests`:
- an arrow sticks at the face it struck, with no velocity, and viewers are sent a 7-tick shake;
- a Survival player within reach picks up the arrow that was shot; one out of reach does not;
- a Creative shooter's arrow is left to Survival players and taken by Creative ones for nothing;
- a mob's arrow gives nothing back;
- an arrow falls again when its block goes;
- a stuck arrow expires after 1200 ticks.

**Non-goals:**
- **`should_bounce: if_no_damage_dealt`** (an arrow that hurt nothing bounces off a body): Zenith removes it, as before. Falcon handles the
  bounce in its own collision code that Zenith's sweep does not model yet; a body that takes no damage from an arrow is rare until
  invulnerable mobs exist.
- **Stuck arrows are not saved.** No actor is persisted yet (finding 6 of `plans/fidelity-2026-11-30.md`, a storage-format change for
  9f); a restart drops them, as it drops every mob.
- **A block's exact shape.** An arrow is planted against the cell's full box, so it floats beside a slab or a fence post; Zenith's
  `BlocksMovement` is per cell. Shape-accurate hits need the collision shapes the movement code does not have either.

**Deferred:** None.

**Verification:** `build/check.sh --full`. Not checked against a real client: the quiver and the pickup animation are worth a look in
Cinnabar.

**Status (December 2026):** Shipped. `Gameplay/Entities/{ProjectileSystem,ProjectileConfig}.cs`, `Ecs/ProjectileState.cs`,
`Gameplay/Inventory/RangedWeaponSystem.cs`, `Gameplay/Ports/ClientPorts.cs`, `Packets/ActorEventPacket.cs`,
`Protocol/EntityProtocol.Feedback.cs`, `zenith.Tests/StuckArrowTests.cs`.
