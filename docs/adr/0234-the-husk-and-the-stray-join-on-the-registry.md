# ADR §234 — The husk and the stray join on the registry, and the sun burns by the pack

> Part of the [decision log](README.md). Code and docs cite this record as `ADR §234`. More species, after phase 10e of `plans/architecture-2026-12-01.md`.

**Context:** After the species registry (ADR §232), pathfinding (ADR §231) and babies (ADR §233), a new species should need only its `mobs.json` row, its own system if it has behaviour of its own, and one registration line. The first species to try it are the two closest to species Zenith already runs:
- **The husk** is a zombie in the pack in all but data:
  - `minecraft:attack` damage 3 with `effect_name` hunger and `effect_duration` 30;
  - the zombie's loot table and a `zombie_husk_baby` form;
  - no `minecraft:burns_in_daylight`;
  - a spawn rule in the desert, which Zenith generates.
- **The stray** is a skeleton in all but data: its own loot, the same `ranged_attack` numbers, `avoid_sun`, `burns_in_daylight`. Its arrow is tipped with slowness (`minecraft:shooter` `aux_val` 19), and it spawns only in snowy biomes, which Zenith does not generate.

Two gaps showed:
- **The sun.** ADR §232's registry made a mob burn in daylight when its pack families include `undead`. The husk is `undead` and does not burn: in the pack, burning is the `minecraft:burns_in_daylight` component (the zombie, skeleton and stray have it, the husk does not).
- **The attack effect.** Falcon's `MobAttack::applyAttackEffect` gives the target `minecraft:attack`'s effect on a landed hit: seconds truncated to ticks, the amplifier 0 by default, and no effect when the duration is 0 or the hit was fatal. Zenith gave none.

**Choice:**
- **`burnsInDaylight` in `mobs.json`** is the presence of `minecraft:burns_in_daylight` in the species' merged components, written by `bedrock-data pack-tables`.
  - `SpeciesRegistry.BurnsInDaylight` answers from it, and `HazardSystem` asks it instead of `IsUndead`. This corrects ADR §232; `IsUndead` still answers the family.
- **The melee row carries `effect`** (`name`, `durationTicks`, `amplifier`) from `minecraft:attack`, when its duration is above zero. `MeleeProfile.Effect` is an `AttackEffect`, with the effect name matched to Zenith's `EffectType`; an unknown name fails the load. `MobCore.TryMeleeAttack` gives it through `EffectSystem.Give` after a landed, unblocked hit on a living player.
- **The husk:**
  - its row: `entity` husk, `groups` `minecraft:zombie_husk_adult`, the `zombie_husk_baby` baby form, melee, targeting, movement and navigation;
  - `HuskSystem` is `ZombieSystem` with the husk's definition. It has no behaviour of its own, so the class only names the system (a `GameSystem` name is per class);
  - its `husk` spawn row in `spawns.json`, which `pack-tables` fills from the pack (desert, weight 240).
- **The stray:**
  - its row: `entity` stray, `groups` `minecraft:ranged_attack`, the hard group, targeting, movement and navigation;
  - `StraySystem` is `SkeletonSystem` with the stray's definition;
  - no spawn row: its pack conditions apply in no biome Zenith generates.
- **The stray's loot:** its third pool drops an arrow with `minecraft:set_potion` (slowness). Zenith's loot carries no item data, so `pack-tables` drops a pool whose entry sets a potion, and reports it, as it already drops pools it cannot honour. The loot note says so.
- **Shared code:**
  - `ZombieSystem` and `SkeletonSystem` are no longer sealed, and each gains a protected constructor that takes a definition;
  - `MobKind` gains `Husk` and `Stray`, with their wire types (`minecraft:husk` with the zombie's metadata, `minecraft:stray`);
  - `EntityModule` adds one `Add` line for each.

**Why:** This is what ADR §232 promised: a species is its row, its system if it has behaviour of its own, and one line. The two corrections are pack data that the husk and the husk's hunger make visible: the sun burns by the component, and an attack's effect is part of the attack.

**Invariants:**
- `HuskAndStrayTests`:
  - the husk's and the stray's profiles are the pack's (hunger 600 ticks; no `burns_in_daylight` for the husk, and the zombie, skeleton and stray have it);
  - a husk's hit leaves hunger;
  - the sun burns a zombie and spares a husk beside it;
  - a stray shoots and hits 10 blocks away, as the skeleton's test does.
- `GameplayCompositionTests` lists the husk and stray systems in tick order and the thirteen `/summon` ids; `SpeciesRegistryTests` lists the thirteen ids.
- `pack-tables` twice gives byte-identical `mobs.json`, `loot_tables.json` and `spawns.json`.
- **Test changes:**
  - `SpeciesRegistryTests`' burning test registers a cow with `burnsInDaylight` rather than an `undead` family, following the correction;
  - `NaturalSpawnTests` takes the known species from the `mobs.json` ids rather than a hand list, and finds the husk's desert row.

**Non-goals:**
- **The stray's tipped arrow.** Its shot is the skeleton's mob arrow: the slowness tip (`aux_val` 19) needs a tipped mob arrow through `ProjectileSystem`, which is another agent's area (the bow). The tipped arrow it drops is dropped from its loot for the same reason.
- **The stray's natural spawning.** No biome Zenith generates matches its spawn rule.
- **Husk and stray conversions** (`convert_to_zombie` in water, a skeleton freezing into a stray). Zenith has no transformation component.
- **The husk jockey on a camel, the drowned, the witch, the slime, the pig, the sheep, the chicken, the wolf.**
  - The drowned needs swimming navigation (`navigation.swim`), which ADR §231 does not port.
  - The witch needs potion throwing and drinking goals.
  - The slime needs jumping movement and splitting.
  - The pig, sheep and chicken need a data-driven passive system: the cow's breeding, feeding and wander are its own code. The chicken also needs egg laying, and the sheep shearing and wool colours.
  - The wolf needs taming and an owner.

  Each of these needs behaviour of its own, not only a row.

**Deferred:** None.

**Verification:** `build/check.sh --full`; `pack-tables` run twice gives byte-identical files. Not checked against a real client.

**Status (December 2026):** Shipped. `tools/bedrock-data/Commands/PackTablesCommand.cs`, `data/{mobs,loot_tables,spawns,manifest}.json`, `Gameplay/Entities/{HuskSystem,StraySystem,ZombieSystem,SkeletonSystem,MobCore,MobDefinition,SpeciesRegistry}.cs`, `Gameplay/Survival/HazardSystem.cs`, `Gameplay/Ports/ClientPorts.cs`, `Protocol/EntityProtocol.Spawns.cs`, `Server/Composition/EntityModule.cs`, `zenith.Tests/{HuskAndStrayTests,GameplayCompositionTests,SpeciesRegistryTests}.cs`.
