# ADR §219 — A death drops its experience, a creeper's blast despawns it, and the world spawn is one point

> Part of the [decision log](README.md). Code and docs cite this record as `ADR §219`. Phase 9d of `plans/fidelity-2026-11-30.md`.

**Context:** The phase 9 audit found, and the code and Falcon (the BDS reimplementation used as reference, ADR §218) confirmed, three differences:
- **Experience on death.** A death set the player's experience to zero, always: no orbs, and keepInventory did not keep it. Falcon's `_killPlayer` path drops `min(100, 7 × level)` points as orbs (`ExperienceManager::getXpDropAmount`), none in Creative, then resets. Under keepInventory it keeps the experience with the items.
- **A creeper's explosion.** It killed the creeper with its own health, so it dropped loot, gave experience and played the death. Falcon's `MobExplode::_explode` blows up and then `despawn()`s the mob.
- **The spawn point.** StartGame told each client its own join position as the world spawn: a returning player was told where they logged out. Respawn and a first join stood at (0, surface, 0), the corner of a block. Falcon keeps one world spawn and stands players at its block's centre (`Level::getSpawnPositionForPlayer`).

**Choice:**
- **Experience is settled when the death concludes** (`PlayerDamageResult.Conclude`), with the inventory. Under keepInventory nothing is dropped and the experience stays. Otherwise `DeathExperience(level)` = min(100, 7 × level) points scatter as orbs where the player fell (0 in Creative), and the experience is cleared.
- **The exploding creeper is removed without a death** (`ActorReplication.RemoveNow`): viewers are told it is gone, and no loot, orbs or death animation follow.
- **One world spawn** (`World.SpawnBlock`): the terrain surface at the origin. StartGame sends it. A first join and every respawn stand at its centre (`World.SpawnFeet`).

**Why:** These are what a player sees on every death and every join, and the references agree on them.

**Invariants:**
- `DeathAndSpawnRulesTests`:
  - the 7-a-level, 100-at-most rule;
  - a level-10 death leaves 70 points of orbs and no experience;
  - keepInventory keeps the experience and drops no orbs;
  - the world spawn is the centre of the surface block at the origin.
- `CreeperSystemTests.Fuse_completes_and_explodes_after_its_full_duration`: no floor drops and no orbs after the blast.
- Three respawn tests now expect the spawn's centre.

**Non-goals:**
- **A saved, movable spawn.** The world spawn is derived from the seed, and nothing can move it yet (no `/setworldspawn`). Saving it in the level data belongs to phase 9f's storage format.
- **Choosing land.** Falcon searches for land when no spawn is saved; Zenith keeps the origin's surface, which is a terrain question for 9g.
- **Personal spawns.** Beds and respawn anchors do not exist yet.
- **A sculk catalyst taking the experience.** There is no sculk catalyst.

**Deferred:** None.

**Verification:** Full suite.

**Status (December 2026):** Shipped. `Gameplay/Survival/{PlayerDamage,MovementSystem}.cs`, `Gameplay/Entities/{ActorReplication,CreeperSystem}.cs`, `World/World.cs`, `Session/{JoinSequence,Handler/LoginSessionHandler}.cs`, `zenith.Tests/{DeathAndSpawnRulesTests,CreeperSystemTests,TeleportAcknowledgementTests,MovementDirtyTests,MovementIntentTests}.cs`.
