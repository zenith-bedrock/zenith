# ADR §207 — An attack-style use is a swing, not a free arrow

> Part of the [decision log](README.md). Code and docs cite this record as `ADR §207`. Phase 9b of `plans/fidelity-2026-11-30.md`.

**Context:** The phase 9 audit found, and the code confirmed, that the UseItem `UseAsAttack` action (3) submitted a projectile intent, and `ProjectileSystem` turned it into an arrow along the player's yaw. That was the first projectile slice, from before items could throw. It checked nothing: whatever the player held (a block, an empty hand), with no bow and no ammunition, on every packet. A modified client could fire arrows with no limit.

**Choice:**
- **`UseAsAttack` relays an arm swing and does nothing else**, like an untargeted click in the air. A real hit on an actor still arrives as `ItemUseOnActor`.
- **Players have no projectile intent.** `PlayerIntents.SubmitProjectileIntent`/`TryConsumeProjectileIntent` and `ProjectileSystem`'s spawn from them are gone. A player's projectile comes only from an item that throws one (snowball, splash and lingering potions), through its own use, which spends the item (`ItemCapabilities.TryPlanThrow` → `ProjectileSystem.LaunchFromPlayer`).
- **An arrow is not thrown by hand.** Using an arrow item in the air used to launch it (tipped or not), which vanilla does not do: an arrow leaves only from a bow or crossbow. `ThrowableKind.Arrow` is gone; the arrow and tipped-arrow projectiles stay, for skeletons and the bow to come.

**Why:** In vanilla nothing launches an arrow except a bow or crossbow that holds ammunition. A path that spends nothing cannot be made fair by a cooldown, so it is removed.

**Invariants:**
- `InventoryTransactionIntentTests.An_attack_style_use_launches_nothing_and_spends_nothing`: the use queues no item use, block edit or attack, and the held stack is unchanged.
- The removal itself: `PlayerIntents` has no projectile signal, so no client packet can reach `ProjectileSystem` without an item.
- `PotionsAndBrewingTests` launches the player's tipped arrow directly, as a bow will.
- `ProjectileSystemTests` now launch their arrows explicitly (`Shoot`), with the same position and velocity as before.

**Non-goals:** The bow and crossbow (charge, ammunition, stuck arrows, pickup) are missing features, not part of this fix. The plan lists them after phase 9 ("Then the bow and riding on rails").

**Deferred:** None.

**Verification:** Full suite.

**Status (November 2026):** Shipped. `Gameplay/WorldInteraction/UseItemResolver.cs`, `Gameplay/Entities/ProjectileSystem.cs`, `Gameplay/Inventory/{ItemCapabilities,ItemUseSystem}.cs`, `Player/{PlayerIntents,HeldAction}.cs`, `zenith.Tests/{ProjectileSystemTests,InventoryTransactionIntentTests,PotionsAndBrewingTests}.cs`.
