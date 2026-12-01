# ADR §227 — A raised shield blocks a hit from the front

> Part of the [decision log](README.md). Code and docs cite this record as `ADR §227`. Phase 10c of `plans/architecture-2026-12-01.md`.

**Context:** Zenith had no shield: a player holding one took every hit. BDS's rules are compiled into its executable; Falcon (`ServerPlayer.cpp`, `_hasShieldReady` to `blockWithShield`, and its call in `ServerNetworkHandlerHealth.cpp`) shows them:
- **Raising.** A player in game, alive and sneaking, with a shield in the main hand or offhand that is not disabled, and not interrupted by an attack, raises it. Raising and lowering set the `Blocking` flag (72) at once and the `TransitionBlocking` flag (73) for 2 ticks.
- **Blocking.** A hit with an origin (an attacker, a projectile, an explosion) is checked against the shield after difficulty scaling and the invulnerability window, before armour. It is blocked when the shield is raised and ready and the origin is in front: `-sin(yaw) * towardX + cos(yaw) * towardZ > 0`.
- **A blocked hit.** It sets the invulnerability window and does nothing else to the player: no health, no hurt animation, no exhaustion. Everyone hears `item.shield.block`. A hit of 3 or more wears the shield by `1 + floor(damage)` (not in Creative). A melee attacker is pushed back 0.4 from the player. A player's axe disables the shield for 100 ticks: it goes down at once, and the client is told the `shield` item cooldown.
- **Attacking lowers it.** A player who attacks while sneaking with a ready shield lowers it for 6 ticks, then raises it again if still sneaking.

**Choice:**
- **`ShieldSystem` owns the shield** (player-input module, right after `PlayerMeleeSystem`, so a player's attack this tick lowers the shield before its tick, as in BDS). Its state is `Player.Shield` (`ShieldState`), a get-only object that only `ShieldSystem` writes. Each tick it ends a finished transition, then raises or lowers the shield through a new transition.
  - **Times are deadlines, not countdowns.** An attack's lowering and transition end at a tick, counted as BDS counts them: the attack's own tick is the first. So an attack on a mob, which Zenith resolves later in the tick than the shield, re-raises the shield at the same tick as an attack on a player.
- **`shield` is a damage stage, for players, between fire immunity and armour.** BDS checks it after difficulty scaling and the invulnerability window and before armour. Fire immunity only refuses fire, which has no origin, so it cannot meet a shield either way; putting the shield after it keeps the plan's order (gate, difficulty, fire immunity, shield, armour).
  - **What it needs travels with the hit.** `DamageHit` carries the tick and a `HitOrigin`: where the source is (an attacker's or projectile's position one step back, an explosion's centre) and whether it disables a shield. `PlayerDamage.ApplyCore` takes the origin from its callers: player melee, mob melee, the golem's slam, projectiles and explosions.
  - **A hit the invulnerability window would ignore is not blocked.** The stage skips it, so it goes on and the window refuses it, as in BDS where the window is checked first.
  - **A blocked hit ends with `DamageVerdict.Blocked`.** The breakdown records the shield taking it to nothing. `ApplyCore` opens the invulnerability window with the blocked amount and wears the shield (`GearWear.WearShield`), and returns `PlayerDamageOutcome.Blocked`, which counts as applied: the attack happened.
  - **`Conclude` does what needs everyone:** the block sound to every player in game, and an axe's disabling (the flags to everyone, the cooldown to the player). No health relay and no hurt.
- **The attacker's push is the attacker's owner's.** `PlayerMeleeSystem` pushes a player attacker through its client (`ShieldSystem.PushBack`, 0.4 up and away). For a mob, `MobCore` reacts to the `Blocked` outcome of its own melee (and the golem's slam) with `ApplyKnockback(id, from, ShieldSystem.KnockbackForce)`, weakened by the species' knockback resistance as BDS's `knockBack` is. The survival layer names no entity type. A mob whose hit is blocked swings and waits its cooldown, but its hit's own effects (a spider's poison) do not apply.
- **A blocked arrow stops.** It neither sets the player on fire nor applies its potion, as in BDS, where only a dealt hit does.
- **Attacking lowers it:** `ShieldSystem.InterruptForAttack` from `PlayerMeleeSystem` and from a player's melee on a mob (`DamageableActorCombatCore`).
- **The wire:**
  - The second flags field is metadata key 92 (`FLAGS_2`, a long; flag 72 is bit 8, 73 is bit 9), as Falcon's `ActorFlags::FLAGS_2_DATA_ID`. `EntityMetadataBuilder.Flags2`, `SetActorDataPacket.Flags2` and `IEntityChannel.SendBlocking` send it alone.
  - A peer that starts seeing a blocking player is told with its spawn.
  - `PlayerStartItemCooldownPacket` (176): the category as a string, then the duration as a signed varint, as Falcon's codec and the protocol schema. `IEntityChannel.SendShieldDisabled` sends it with the `shield` category.
  - `SoundCue.ShieldBlock` is the named sound `item.shield.block` (`PlaySound`), as Falcon's `PlaySoundName::SHIELD_BLOCK`.

**Why:** The shield is the most used defence in combat. It is a damage stage: ADR §225 made the stages one list so that it would be one entry in its place, not branches in every caller.

**Invariants:** `ShieldTests`:
- sneaking with a shield raises it, with the transition flag for 2 ticks; without a shield it stays down;
- a hit from the front is blocked and takes nothing; a hit from behind is not;
- a hit of 3 or more wears the shield by `1 + floor(damage)`;
- a player's axe disables it for 100 ticks and tells the cooldown, and the attacker is pushed back;
- a hit the invulnerability window ignores is not blocked and wears nothing;
- attacking lowers it: down for the attack's tick and the four after it, up again on the fifth while still sneaking;
- the `FLAGS_2` entry (key 92, bits 8 and 9) and the cooldown packet's bytes.

`DamageStagesTests` pins the seven stages in order; `GameplayCompositionTests` pins `ShieldSystem`'s place.

**Non-goals:**
- **The ravager's reaction to a blocked hit** (`onAttackBlocked`): Zenith has no ravager.
- **Thrown tridents and their loyalty on a block:** Zenith has no thrown trident.
- **Knockback resistance from a player attacker's armour** (netherite): BDS's `knockBack` weakens the push by it; Zenith models no armour knockback resistance, so this push ignores it, as every other push Zenith sends a player does.

**Deferred:** None.

**Verification:** `build/check.sh --full`.

**Status (December 2026):** Shipped. `Gameplay/Survival/{ShieldSystem,DamageStages,DamagePipeline,PlayerDamage,GearWear,HealthState}.cs`, `Gameplay/Entities/{PlayerMeleeSystem,MobCore,GolemSystem,ProjectileSystem,DamageableActorCombatCore}.cs`, `Gameplay/WorldInteraction/Explosion.cs`, `Player/Player.cs`, `Packets/{EntityMetadata,SetActorDataPacket,PlayerStartItemCooldownPacket,ProtocolInfo}.cs`, `Protocol/{EntityProtocol.ActorData,EntityProtocol.Ports,WorldProtocol}.cs`, `Gameplay/Ports/{ClientPorts,ClientVocabulary}.cs`, `Server/Composition/PlayerInputModule.cs`, `zenith.Tests/{ShieldTests,DamageStagesTests,GameplayCompositionTests}.cs`.
