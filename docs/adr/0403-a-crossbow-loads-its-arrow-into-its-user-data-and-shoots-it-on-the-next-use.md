# ADR §403 — A crossbow loads its arrow into its user data and shoots it on the next use

> Part of the [decision log](README.md). Code and docs cite this record as `ADR §403`. Step 1 of the mechanics work (bow and crossbow).

**Context:** After the bow (ADR §401) a crossbow still did nothing. In BDS (Falcon's `CrossbowItem`):
- a use of an empty crossbow starts loading if there is an arrow (or the player is in Creative), with the `crossbow.loading.start`
  sound; after 25 ticks of use (5 fewer per Quick Charge level) the arrow leaves the inventory, the crossbow takes 2 durability points,
  `crossbow.loading.end` plays and the use ends by itself;
- the loaded arrow lives in the crossbow's user data as a `chargedItem` compound: the whole arrow stack (`Name`, `Count` 1, `Damage` = the
  arrow's aux, `WasPickedUp`) and its `LoadTick`. The client shows the crossbow loaded only when that stack has its `Count`;
- a use of a loaded crossbow, more than 5 ticks after it loaded, shoots the pack's `minecraft:player_crossbow_arrow` (power 3.15) at full
  power, critical, with `crossbow.shoot`, and removes `chargedItem`. A Survival shooter's arrow can be picked up again; a Creative one's
  cannot;
- letting go before the arrow is in leaves the crossbow empty.

**Choice:**
- **`CrossbowCharge`** reads and writes the `chargedItem` compound in the stack's user data (`ItemUserData.TagBase64`), keeping every other
  tag and the wear, so a loaded crossbow travels in the inventory packets and persists as any enchanted stack does (ADR §148, §189).
- **`RangedWeaponSystem`** handles the crossbow beside the bow: the use starts loading (`Player.RangedDraw`), the tick loads it at 25 ticks
  and ends the use, the release before that cancels, and a use of a loaded crossbow shoots it. A Creative player with no arrow loads a
  plain one.
- **Three `SoundCue`s** map to `crossbow.loading.start`, `crossbow.loading.end` and `crossbow.shoot`.

**Why:** The NBT layout is what the client reads to draw a loaded crossbow and what BDS saves, so it is the state; a second copy on the
player would disagree with the stack the moment it is moved or dropped. The timings and the wear are Falcon's. The 2-point wear on loading
is Falcon's `damagePlayerHeldItem(player, 2)`; no capture was taken to check it against BDS.

**Invariants:** `CrossbowTests`:
- it loads after 25 ticks of use, taking an arrow and 2 durability, and ends the use;
- let go early, it stays empty and keeps the arrow;
- a loaded crossbow shoots the crossbow arrow at about 3.15 blocks a tick, critical, with the arrow as its pickup, and is empty again;
- it does not fire within 5 ticks of loading;
- a tipped arrow stays tipped in the crossbow and in flight;
- Survival without an arrow does not load; Creative loads a plain one without wear;
- the charge keeps the crossbow's other user data and round-trips.

**Non-goals:**
- **Quick Charge, Multishot and Piercing** are enchantment effects (step 3 of the mechanics work); the load time is the unenchanted 25.
- **Fireworks as crossbow ammunition** need firework rockets as projectiles, which Zenith does not have.
- **`crossbow.loading.middle`**: Falcon defines it but never sends it, and no capture shows BDS sending it, so Zenith does not.
- **Mobs with crossbows** (pillagers, piglins) are not species Zenith has.

**Deferred:** None.

**Verification:** `build/check.sh --full`. Not checked against a real client: the loaded crossbow's look depends on the client reading the
`chargedItem` tag from the inventory packet, which is worth checking in Cinnabar.

**Status (December 2026):** Shipped. `Gameplay/Inventory/{CrossbowCharge,RangedWeapons,RangedWeaponSystem}.cs`,
`Gameplay/Ports/ClientVocabulary.cs`, `Protocol/WorldProtocol.cs`, `zenith.Tests/CrossbowTests.cs`.
