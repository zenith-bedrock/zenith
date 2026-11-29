# ADR §187 — Rewrite the pack-owned fields of the mob, loot, spawn and biome tables from the BDS packs

> Part of the [decision log](README.md). Code and docs cite this record as `ADR §187`. Closes the last item of phase 3 of `plans/codebase-diagnosis-2026-11-28.md` (S3, table row "Loot tables, spawn rules, mob stats, biome tags/climate").

**Context:** Measured at `902a7de`: `mobs.json`, `loot_tables.json`, `spawns.json` and `biome_tags.json` were copied by hand from the BDS behaviour packs at some earlier version, and nothing checked them. Against the 1.26.63.1 packs: the spider hit for 3 (the pack says 2); the skeleton was immune to lightning (the pack gives that only to the skeleton-trap horsemen); the iron golem and the bat took fall damage (the pack's damage sensor cancels it); the cod had 6 health (3) and lacked its `aquatic` family; the ocean and forest lacked tags; the spawn rows carried an ocean exclusion the pack does not have (the spawner already needs solid ground). Phase 3's criterion is that `refresh` regenerates these files from the packs.

**Choice:**
- **`bedrock-data pack-tables` rewrites every field the pack states, and keeps every field the server decides.** It reads the layered `vanilla*` packs with `BdsPack`. Zenith decides, and the files keep: which species exist, the BDS entity file and component groups each one is (`entity`, `groups`, merged over the entity's components in that order), whether it has a melee attack and its reach and cooldown, the knockback push, the death animation, which species spawn naturally, the spawn categories, and which biomes the world generator produces. The pack decides, and the command rewrites: health, families, attack damage, knockback resistance, loot table, kill experience and damage sensors; the loot tables; weight, herd and filters of each spawn condition; biome tags and climate.
- **Each rewrite the server needs is a stated rule, not an edit.** The rules are listed in each file's note and in the command. Loot: `looting_enchant` and `furnace_smelt` are dropped, `killed_by_player_or_pets` is `killed_by_player`, `random_chance_with_looting` is `random_chance` at its base chance, a pool gated on `killed_by_entity`, `passenger_of_entity` or `is_baby` is dropped, and legacy item names resolve through the recipe alias table. Mobs: the kill experience parses the three `on_death` forms the pack uses, and the equipment bonus is 0 (Zenith mobs carry no equipment); a damage sensor trigger is copied only if it has no event or one the server handles (`MobEvents.Handled`); the shorthand `other_with_families` filter becomes `is_family` on the other actor. Spawns: one row per pack condition whose biome filter holds in a biome Zenith generates; the brightness, difficulty, block and biome filters become BDS filters; `permute_type` and `density_limit` are not modelled; a missing herd is one mob. Anything the command does not know fails the run instead of being guessed.
- **A biome tag in a filter is valid when some vanilla biome carries it** (from the BiomeDefinitionList data), not only Zenith's five, because pack filters exclude tags such as `sulfur_caves`.
- **The spawn category for animals is `animal`**, the pack's `population_control` name.

**Why:** A hand copy cannot tell when it drifts; a generated one can (`refresh --check`). Splitting the files would put the species' Zenith rules and pack facts in two places for one row; the command reading the Zenith fields back keeps one row per species and still fails on any pack-owned difference. PocketMine and Dragonfly type these values in code; Falcon keeps hand tables; none regenerates them.

**Invariants:** `refresh --check` reproduces all four files byte for byte. The loaders still reject anything the server cannot honour (unknown loot construct, unhandled sensor event, unknown biome tag), so a rule the command forgot fails at boot in every test fixture.

**Non-goals:** Modelling the dropped constructs (enchantments, pets, burning mobs, jockeys, variants, density limits).

**Deferred:** None.

**Verification:** Full suite and Benchmarks build; `refresh --check` passes. Changed tests follow the pack: spider damage 2, a skeleton struck by lightning burns, a cod has 3 health.

**Status (November 2026):** Shipped. `tools/bedrock-data/Commands/PackTablesCommand.cs`, `Gameplay/Entities/MobEvents.cs`, `World/BiomeCatalog.cs`, `data/{mobs,loot_tables,spawns,biome_tags}.json`.
