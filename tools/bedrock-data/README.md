# Stable Bedrock asset import

Developer tooling only. All tooling is the C# `bedrock-data` CLI (`dotnet run --project tools/bedrock-data -- <command>`, tests in `tools/bedrock-data.Tests`). The one exception is the Endstone plugin in `endstone/`: Endstone only loads Python plugins, so that script cannot be C#. Runtime loads embedded assets and does not download BDS or run Endstone. Every file under `src/zenith/data` is listed in `src/zenith/data/manifest.json` with its source and SHA-256; the server verifies them at boot (ADR 185).

## Protocol 2225 data (BDS 1.26.63.1)

The current data is derived from a stock BDS 1.26.63.1 join capture (`bds-reference/out/join`, raw packet bodies plus their sha256) and checked byte for byte against it:

```powershell
dotnet run --project tools/bedrock-data -- catalogs <capture> src/zenith/data
dotnet run --project tools/bedrock-data -- update-block-states <block_states.nbt> src/zenith/data/block_palette.nbt <family>...
dotnet run --project tools/bedrock-data -- join-data <capture> src/zenith/data
dotnet run --project tools/bedrock-data -- join-static <capture> src/zenith/data --bedrock-version 1.26.63.1 --protocol 2225
dotnet run --project tools/bedrock-data -- manifest src/zenith/data
```

- `catalogs` decodes ItemRegistry and CreativeContent into `item_palette.json` and `creative_items.json`; the golden tests re-encode them to the captured bodies.
- `update-block-states` replaces named block families in the palette with a reference state list (Dragonfly `block_states.nbt`, MIT) and computes their network ids (FNV-1a 32 over the little-endian NBT of `{name, states}`). Changed families are confirmed against a running BDS by placing them and reading the UpdateBlock runtime id.
- `join-data` decodes the vanilla join packets (biomes, voxel shapes, camera and aim-assist presets, trim data, entity identifiers and properties, jigsaw structures) with the server's own typed packets into `data/join/*` and `jigsaw_structures_data.nbt`. Nothing is replayed as bytes; `JoinDataGoldenTests` re-encodes each packet to its captured hash.
- `join-static` keeps the three captured packets the server decodes into a model at load (world clocks, default game rules, unlocked recipes).
- `vanilla-dump` and `block-properties` build the item and block facts and the block properties (see below).
- `pack-tables` rewrites the pack-owned fields of `mobs.json`, `loot_tables.json`, `spawns.json` and `biome_tags.json` from the behaviour packs (ADR 187): health, families, attack, loot, experience and damage sensors of each species' entity and component groups; loot tables with the rewrites listed in the file note; the spawn conditions that apply in Zenith's biomes; biome tags and climate. The fields the server decides (which species, reach, cooldown, knockback push, spawn categories, which biomes) are read back from the files.
- `furnace-recipes` turns the `minecraft:recipe_furnace` files of the behaviour packs into `furnace_recipes.json` (ADR 188): input item or input tag, output, count and the stations that cook it (furnace, blast furnace, smoker, campfire, soul campfire). Legacy names in the packs go through the recipe aliases, and every name must be in the item registry. The fuel times in `furnace_fuels.json` are hand-authored from PocketMine's Bedrock values, because BDS reports no fuel value for native items. The experience per output in `furnace_experience.json` is hand-authored from the minecraft.wiki Experience table (Bedrock values), because the packs carry none.
- `manifest` recomputes the hashes and fails on a data file without a recorded source; `refresh` runs all of the above and, with `--check`, proves the committed data is what its sources produce.

## Endstone bundle (protocol 2193, historical)

The bundle import below produced the 2193 block palette. It is kept for regenerating a palette from a fresh Endstone export; biomes and the other join packets now come from `join-data`.

## Extract a bundle

1. Install Endstone and the matching official BDS in a temporary directory. Verify the archive SHA-256 against Endstone's release metadata. Use a separate offline test world and ports.
2. Install `endstone/endstone_zenith_data.py` as an Endstone plugin, with entry point `zenith_data=endstone_zenith_data:DataExportPlugin`. Supply `block-candidates.json` and `item-candidates.json` in the BDS working directory. The former is a JSON array of typed block entries (`name`, `states`, with each state containing `type` and `value`) from the previous palette plus reference states; the latter is the decoded BDS ItemRegistry (`itemstates`). The plugin queries BDS for each candidate, expands new state domains, discovers new block types from the item registry, and writes `exported-blocks.json`. Resolve every reported error before import. Candidate enumeration is not a guarantee of all hypothetical states; only states returned unchanged by BDS are accepted.
3. Use the separate smoke-bot's matching protocol codec to capture packet **bodies** for ItemRegistry and CreativeContent. Decode the captures with that codec. Check exact ItemRegistry roundtrips before importing. The current CreativeContent decoder succeeds, but its encoder differs from the original capture; the creative dump remains a reference for the curated runtime catalog.
4. Normalize item entries into `name`, signed `id`, `component_based`, `version` (legacy=0, data_driven=1, none=2), and optional `component_nbt_b64` containing Network NBT for non-empty definitions. Preserve definitions independently of the component-based flag. Normalize creative groups/items into the existing reference JSON shape, resolving signed block runtime IDs against the validated block export; `block_state_b64` and creative `nbt_b64` use little-endian NBT.

The input directory must contain:

```text
server/exported-blocks.json
capture/item_registry.bin
capture/item_registry-decoded.json
capture/item_palette.json
capture/creative_content.bin
capture/creative_items.json
```

Capture and normalization belong to the external bot workflow; this CLI does not automate them. Keep raw bundles outside the C# checkout.

## Import and verify

Run from the repository root (replace the bundle path):

```powershell
dotnet run --project tools/bedrock-data -- import C:/Temp/verified-bundle --bedrock-version 1.26.52.3 --protocol 2193 --endstone-version 0.11.13 --bds-sha256 2c9b98d07d2504786996f2335980e88bd969b4a77514925e75471a1349995825
dotnet test zenith.sln -c Release
```

The importer checks the exported version, unresolved errors, duplicate item names and the set of non-empty component definitions. It writes deterministic gzip BigEndian block NBT and normalized item/creative JSON, and prints a summary with source and output hashes; update the sources in `manifest.json` and run `manifest` afterwards. It does not itself perform the capture roundtrip checks or validate the supplied archive file.

Use a fresh `ZENITH_DATA` directory and run `smoke:join` from the sibling bot. Old persisted numeric IDs require a separate version-aware migration before reuse. No operator world is deleted by the importer.

## Recipes

`src/zenith/data/recipes.json.gz` is built from the behaviour packs a stock BDS loads (see below), never from a wire capture:

```powershell
dotnet run --project tools/bedrock-data -- recipes <bds root> <item_registry.json> src/zenith/data/recipes.json.gz --verify <capture dir>
```

It emits the pack's `crafting_table` shaped/shapeless recipes (legacy spellings and `data` values resolved through
the explicit tables in `Recipes/RecipeTables.cs`), the colour-dyeing families BDS builds in code (wool, wool slab/stairs, shulker box,
bundle, cushion, harness) and the few vanilla recipes BDS registers in code (slabs, small wood parts, ...), all keyed
by real item names. Items with a variant (bed/banner colour, ...) carry an aux (ADR §147). Recipes whose variant lives in stack NBT
(firework stars/rockets) or needs a potion model (tipped arrows) are counted and not emitted. `--verify` takes a CraftingData capture as an ORACLE only: it fails if any aux-free
grid recipe a real BDS sends has no equivalent here. Current data: BDS 1.26.63.1 (3819 recipes, 4045 wire grid recipes matched, 0 missing; 44 tipped-arrow and 41 stack-NBT wire
recipes not emitted).

## How BDS loads its catalogs (observed)

`BdsPack.cs` reads them the way BDS does: `behavior_packs/vanilla` + `vanilla_<version>` packs applied in version
order, later files replacing earlier ones of the same name, shipped as `.brarchive` containers (format documented in
the module). Recipes, items, item catalog (creative groups), biomes, entities, loot, trading, spawn rules, structures and
the 98 newest data-driven blocks live there as plain behaviour-pack JSON. Classic blocks and the legacy
`(name, data)` -> flattened item table are compiled into the executable.

BDS also *generates* recipes in code (colour dyeing, slabs, ...): the extractor reproduces those from rules and the
`--verify` oracle proves nothing a stock BDS can craft is missing.

## Item and block facts from a running BDS (ADR 186)

`src/zenith/data/vanilla_items.json` and `vanilla_blocks.json` record what a stock BDS reports through its `@minecraft/server` script API: item tags, max stack size and max durability; block tags, which tools get loot, and which blocks fall. Tool kinds and tiers, recipe tags, stack sizes, durability, dig and harvest rules and gravity are all read from them.

1. Copy `bds-dump/` into an isolated copy of the BDS install as `development_behavior_packs/zenith_dump`, and list it in the test world's `world_behavior_packs.json` (`[{"pack_id":"6f1a3c52-8f0e-4b8e-9a51-2d7c4e1b9a01","version":[1,0,0]}]`). Use an offline flat world (`online-mode=false`, `allow-list=false`, `level-type=FLAT`, `content-log-console-output-enabled=true`) and ports nothing else uses.
2. Start that BDS with no player. The pack waits for the world, then prints one `ZDUMP|` line per item and block (loot is rolled 32 times per sampled tool, 128 for the bare hand, one block per job step to stay under the 10 s script watchdog), sets every block in mid-air on a grid inside a ticking area to see which ones fall, and prints `ZDUMP|end`. Stop the server after that line.
3. Keep only the `ZDUMP|` lines as `bds-reference/out/vanilla_dump.txt`, then run `vanilla-dump`. It refuses a dump without its end marker or with a gravity probe error.

```powershell
dotnet run --project tools/bedrock-data -- vanilla-dump ../bds-reference/out/vanilla_dump.txt src/zenith/data
```

What the dump cannot see: BDS does not expose hardness or the food and armor values of native items to scripts (food and armor rows stay hand-authored, and a test checks that every item BDS tags `minecraft:is_food` or `minecraft:is_armor` has one). Loot is rolled for a block's default state without its block entity, so drops a block entity or another state decides (banners, the decorated pot) read as none; a test fails if a supported block in that situation declares a drop of its own.

## Block properties

`src/zenith/data/block_properties.json`: hardness, blast resistance and light for every block type of minecraft-data's Bedrock `blocks.json` (MIT; it lists exactly the 1480 block types BDS 1.26.63.1 registers), and flammability and flame encouragement from the frozen PocketMine-derived table in `reference/pocketmine_block_fire.json` (LGPL-3.0; 0 for the blocks it lacks, which the command counts).

```powershell
dotnet run --project tools/bedrock-data -- block-properties <minecraft-data>/data/bedrock/1.26.60/blocks.json src/zenith/data --source "PrismarineJS/minecraft-data 3.119.0 data/bedrock/1.26.60/blocks.json (MIT)"
```

## Refresh: regenerate everything, or prove nothing drifted

`refresh` runs `catalogs`, `join-data`, `join-static`, `recipes` (with its CraftingData oracle), `furnace-recipes`, `vanilla-dump`, `block-properties`, `pack-tables` and `manifest` against `bds-reference`. With `--check` it writes into a scratch copy and fails if any committed file differs from what its sources produce.

```powershell
dotnet run --project tools/bedrock-data -- refresh ../bds-reference src/zenith/data --minecraft-data <minecraft-data>/data/bedrock/1.26.60/blocks.json --check
```

Not regenerated by `refresh`, each for its reason: `block_palette.nbt` (the Endstone export of the 1.26.52 palette plus the families `update-block-states` takes from Dragonfly), `legacy/item_ids_2193.json` (a frozen migration table), `block_definitions.json` (Zenith's own rules) and the files the manifest marks hand-authored.
