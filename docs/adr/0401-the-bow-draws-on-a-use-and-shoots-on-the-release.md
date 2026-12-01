# ADR §401 — The bow draws on a use and shoots on the release

> Part of the [decision log](README.md). Code and docs cite this record as `ADR §401`. Step 1 of the mechanics work (bow and crossbow).

**Context:** ADR §207 removed the free arrow and left the bow missing: holding a bow did nothing. In BDS (Falcon's `BowItem` and
`RangedWeaponHelpers`, the same rules):
- the client sends a use (`UseItem` click-air) when the button goes down and an `ItemRelease` when it goes up;
- the use starts drawing only when the player has an arrow (offhand first, then the inventory) or is not in Survival or Adventure;
- the release shoots when the bow was drawn for at least 3 ticks and the draw force `min((t² + 2t) / 3, 1)` (t in seconds) is at least
  0.1; the arrow is the pack's `minecraft:player_arrow` (power 3.0, uncertainty 1) launched at `power × force`, critical at full force;
- a shot spends one arrow (a tipped arrow carries its potion) and one point of the bow's durability, and plays the `bow` sound;
- peers see the draw through the `UsingItem` actor flag.

Two things Zenith's projectiles lacked stood in the way:
- **A fast arrow passed through things.** A projectile tested only the point where its step ended. At 3 blocks a tick that skips a
  player's 1.1-block-wide box and one-block walls.
- **A player's projectile never hit a player** (`FindHitPlayer` refused any player-owned shot), which was right only while nothing a
  player threw could hurt. With the bow it would make player-versus-player arrows pass through.

**Choice:**
- **`RangedWeaponSystem`** (`ranged-weapons`, right after `item-use`) owns the draw. `UseItemResolver` turns a click with a bow (in the
  air or on a block that does not open or toggle) into a `RangedUseIntent.Start`; `HeldActionSystem` turns a release into
  `RangedUseIntent.Stop`. The draw is `Player.RangedDraw` (slot, stack, start tick), written only by this system. Switching slots, the
  bow changing in its slot, death or leaving the game end it.
- **The shot** is Falcon's: `RangedWeapons.DrawForce`, the 3-tick minimum, offhand-first ammunition, Creative spending nothing,
  `ProjectileSystem.LaunchFromPlayer` with the power scaled by the force and the pack's gaussian spread
  (`0.0075 × max(uncertainty_base − difficulty × uncertainty_multiplier, 0)`), `Critical` at full force (ADR §400), one durability point.
- **A projectile's step is swept.** `ProjectileSystem.Sweep` clips the step's segment against every candidate body box (the same boxes
  as before) and walks the cells it crosses (a voxel traversal); the first touch is the hit. `Aabb.TryClipSegment` is the slab test.
- **A player's projectile hits other players**, never its shooter, as a mob's does.
- **`SoundCue.BowShoot`** maps to the `bow` level sound.

**Why:** Each number is Falcon's reading of BDS, and the flow (use, then release on the loop with the held claim checked) is the one
food already uses (ADR §157, §183). A swept step is what any real projectile needs once it is fast; Falcon clips the motion the same
way. Dragonfly and PocketMine also let a player's arrow hit another player; refusing it was a placeholder from before the bow.

**Invariants:**
- `BowTests`:
  - the draw-force curve at 0, 10, 20 and 40 ticks;
  - a full draw shoots at about 3 blocks a tick, critical, and spends one arrow and one durability point;
  - a half draw is slower and not critical; a release before 3 ticks shoots nothing and spends nothing;
  - Survival without an arrow does not draw; Creative needs none and spends nothing;
  - the offhand's arrows go first; a tipped arrow carries its potion;
  - switching away ends the draw;
  - a player's arrow hits another player and never its shooter.
- `ProjectileSystemTests`: the existing hit tests pass with the swept step; a fast arrow hits a body its step crosses.
- `GameplayCompositionTests` pins `ranged-weapons` after `item-use`.

**Non-goals:**
- **Arrows sticking in the ground and their pickup** are ADR §402's.
- **The crossbow** is ADR §403's.
- **Power, Punch, Flame and Infinity** are enchantment effects (step 3 of the mechanics work).
- **The shooter's own momentum** is not added to the arrow: Falcon's `spawnProjectile` does not add it either, and no capture says BDS does.
- **An arrow hitting its own shooter** (shot straight up) never happens: the shooter is excluded for the arrow's whole flight. BDS lets an
  arrow hit its shooter after it has left the shooter's box; Zenith keeps the simpler exclusion until a capture shows the exact rule.

**Deferred:** None.

**Verification:** `build/check.sh --full`. Not checked against a real client: the draw animation (the `UsingItem` flag) and the
`bow` sound are worth a look in Cinnabar.

**Status (December 2026):** Shipped. `Gameplay/Inventory/{RangedWeapons,RangedWeaponSystem,HeldActionSystem}.cs`,
`Gameplay/WorldInteraction/UseItemResolver.cs`, `Gameplay/Entities/ProjectileSystem.cs`, `Geometry/Aabb.cs`,
`Player/{RangedUse,Player,PlayerIntents}.cs`, `Gameplay/Ports/ClientVocabulary.cs`, `Protocol/WorldProtocol.cs`,
`Server/Composition/WorldModule.cs`, `zenith.Tests/{BowTests,ProjectileSystemTests,PotionsAndBrewingTests,GameplayCompositionTests}.cs`.
