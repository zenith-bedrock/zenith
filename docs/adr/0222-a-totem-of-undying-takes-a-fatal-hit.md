# ADR §222 — A totem of undying takes a fatal hit

> Part of the [decision log](README.md). Code and docs cite this record as `ADR §222`. Phase 9d of `plans/fidelity-2026-11-30.md`.

**Context:** The phase 9 audit found that there was no totem of undying: a player holding one died like anyone else. Falcon's damage path (`ServerNetworkHandler` health handling, `TotemItem::consume`) shows how BDS uses it:
- **When it fires.** A hit that would leave the player below one health, other than `outOfWorld` or `suicide`, is taken by a totem in the offhand, or else in the main hand.
- **What it does.** The player is set to one health and stops burning. Every effect is cleared, then the player gets Regeneration II for 40 s, Fire Resistance for 40 s and Absorption II for 5 s.
- **What follows.** One totem is used up, and everyone around gets the `ConsumeTotem` actor event (65) and the `SoundTotemUsed` level event (1052).

**Choice:**
- **`TotemOfUndying`** holds the rule.
  - `WouldBeFatal`: the hit, after armour and resistance, would leave health plus absorption below one.
  - `TryUse`: uses up a totem, offhand first, then the main hand.
  - `Apply`: the effects and what everyone is told.
- **`PlayerDamage.ApplyCore` checks it before the health changes.** For any cause but the void, a fatal hit with a totem holds the player at one health (`Player.HoldAtOneHealth`) and returns `SavedByTotem`. `Conclude` then puts the fire out (through `Living`, which owns burning), applies the effects and tells everyone, as a hurt.
- **The wire:** `ActorEventPacket.EventConsumeTotem`, `IEntityChannel.SendTotemUsed`, and `SoundCue.TotemUsed` mapped to level event 1052.

**Why:** A totem is a survival item players rely on, and the rule is short and fully shown by the reference.

**Invariants:** `TotemOfUndyingTests`:
- an offhand totem takes a fatal hit: one health, no fire, the three effects, used up, and the event sent;
- a main-hand totem works when the offhand has none;
- without a totem, or in the void, the player dies;
- a hit that leaves one health does not use the totem.

**Non-goals:**
- **The totem particle.** Falcon's `spawnParticleEffect` of `minecraft:totem_particle` is not sent; the client draws its own animation from the actor event.
- **Mobs.** Mobs holding a totem (a vindicator's) do not exist.
- **Suicide.** Zenith has no suicide cause. `/kill` hits as the void, so a totem does not save its target, as with BDS's `/kill`.

**Deferred:** None.

**Verification:** Full suite.

**Status (December 2026):** Shipped. `Gameplay/Survival/{TotemOfUndying,PlayerDamage}.cs`, `Player/Player.cs`, `Packets/{ActorEventPacket,LevelEventPacket}.cs`, `Protocol/{EntityProtocol.Feedback,WorldProtocol}.cs`, `Gameplay/Ports/{ClientPorts,ClientVocabulary}.cs`, `zenith.Tests/TotemOfUndyingTests.cs`.
