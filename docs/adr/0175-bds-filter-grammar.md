# ADR §175 — Rules are BDS filters, validated at load

> Part of the [decision log](README.md). Code and docs cite this record as `ADR §175`. Written after the fact (plan 005 phase C, `35c5aa2`) by plan 006 step 0.

**Context:** Spawn rules used ad hoc keys (`time`, `light`, `biomes`, `onBlock`), the Peaceful skip and the sun burn were code, and each new condition meant a new key and a new branch. The BDS pack expresses all of these (spawn rules, `damage_sensor`, `environment_sensor`, `burns_in_daylight`) with one recursive filter language.

**Choice:**
- `Gameplay/Filters/` holds the BDS grammar: `test`, `subject`, `operator`, `value`, `domain`, with `all_of` / `any_of` / `none_of` (a bare list is `all_of`).
- `FilterParser` checks every node at load against a `FilterRegistry` instance; an unknown test, domain, operator, value or subject fails with the node's path. A new test is one `Add*` line in the registry.
- `FilterContext` is the subject cell; light, biome and sky are read only when a test asks.
- Users: `data/spawns.json`, `data/entity_rules.json` (`burns_in_daylight`), the `damageSensor` rows of `data/mobs.json`, and `BiomeCatalog` (`data/biome_tags.json`) for biome tags and climate.

**Why:** One evaluator with BDS spellings lets data be compared with the pack line by line. PocketMine and Dragonfly have no equivalent (their conditions are code), so BDS is the only reference.

**Invariants:** `FilterTests`; a malformed data file fails at boot, not at the first evaluation. Since `f9b06be`, a `damageSensor` event that no species system handles also fails at boot (`MobCore`).

**Non-goals:** Full component groups and events; the evaluator and data shapes leave room for them.

**Deferred:** Subjects other than `self` and `other` wait for the first rule that names another actor. `FilterRegistry.Default` is a process-wide static (plan 006 step 1).

**Verification:** `FilterTests`, spawn and sun-burn tests. No real-client run.

**Status (November 2026):** Shipped. `Gameplay/Filters/*`, `Gameplay/Entities/EntityRules.cs`, `World/BiomeCatalog.cs`.
