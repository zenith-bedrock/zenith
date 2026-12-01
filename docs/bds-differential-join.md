# Zenith vs stock BDS: what each sends to the same client at join

**How this was made (2026-11-12).** The same offline bot (`bedrock-protocol`, version 1.26.60 schema, protocol 2225) joined
Zenith (flat world, fresh `ZENITH_DATA`) and the stock BDS 1.26.63.1 (`bds-reference/bds`, default world), stayed 8 s after
spawn and recorded every parsed packet. 628 packets from Zenith, 984 from BDS, 0 decode errors on either side. World-dependent
traffic (chunks, entities, movement) was not compared. **This is a list of observed differences, not a verdict**: BDS is the
reference for what a client expects, but some differences are configuration (difficulty, view distance) and some may be
harmless. Nothing here was checked with a retail client. The capture script was a throwaway (it lived in the smoke bot's
`capture/` and was deleted); the method is easy to redo from `bds-reference/capture-damage.ts`.

## Packets BDS sends during join that Zenith never sends

| Packet | What it carries | Why it may matter |
|---|---|---|
| `unlocked_recipes` | the recipe book contents (`initially_unlocked`, thousands of ids) | With an empty book the client has no recipe to click, so the recipe-book path (`CraftRecipeAuto`, ADR 146/§auto-craft) that Zenith implements may never be exercised by a real client. |
| `available_entity_identifiers` | NBT list of every entity identifier | Client-side entity definitions; absent here. |
| `game_rules_changed` + `start_game.gamerules` | 39 gamerules (`keepInventory`, `fallDamage`, `showCoordinates`, `doDayLightCycle`, ...) | Zenith's `start_game.gamerules` is **empty**, so the client believes every rule is at its client default and there is no server rule model behind it at all. |
| `sync_world_clocks` (x2) | the 1.26 world clock sync | Zenith uses repeated `set_time` instead (every ~1 s). Whether the client still honours `set_time` for the day cycle was not checked. |
| `sync_entity_property` (x13) | synced entity properties | Needed for entities that define properties; absent. |
| `player_list` (x2) | the joining player's own record | Zenith sends player records only for peers. |
| `voxel_shapes` | collision shapes | Client prediction. |
| `player_hotbar` | selected slot | Zenith never tells the client its selected slot. |
| `set_difficulty`, `set_commands_enabled` | | Duplicates of `start_game` fields in BDS, absent in Zenith. |
| `trim_data`, `camera_presets`, `camera_aim_assist_presets`, `camera_spline`, `player_fog`, `current_structure_feature`, `level_event_generic`, `set_health` | | Smithing trims, camera system, fog, structure feature, health. |
| `server_to_client_handshake` | encryption handshake | BDS encrypts even with `online-mode=false`; Zenith does not (a design choice, not checked). |

## Status after the fixes (2026-11-12)

Each of these now matches the BDS capture, and every one has a golden test against the captured bytes; none was checked with a
retail client, and the re-capture below shows what the bot sees, not what the game renders.

| BDS packet | Zenith now | Source of the content |
|---|---|---|
| `voxel_shapes`, `sync_entity_property` x13, `available_entity_identifiers`, `player_fog`, `camera_presets`, `camera_aim_assist_presets`, `camera_spline`, `trim_data` | replayed verbatim at BDS's positions | `bedrock-data join-static` -> `data/join_static/` (manifest records BDS build, protocol, sha256) |
| `game_rules_changed` + `start_game.gamerules` | the 39 rules, modelled (`Rulebook/GameRules`), replicated on every change, persisted in the world store | defaults, order and types read from the capture, not typed in |
| `sync_world_clocks` (state, then registry) | sent at the BDS positions with our world time; the six time markers and ids are BDS's | capture, decoded and re-encoded byte for byte |
| `unlocked_recipes` | BDS's initially-unlocked list kept to recipes this server has (2 of 20: the other 18 are furnace recipes Zenith lacks) | capture |
| `set_difficulty`, `set_commands_enabled`, `player_hotbar`, `set_health` | sent | bodies equal the captured ones |

**Re-capture after the fixes** (same bot, 547 packets from Zenith, 0 decode errors): of the 58 packets BDS sends at join, the only
ones Zenith still never sends are the four left out on purpose below (`server_to_client_handshake`, `level_event_generic`,
`player_list` for self, `current_structure_feature`); the others are present with the same counts, except `update_abilities`
(1 vs 2) and `respawn` (1 vs 3), and `inventory_content` (more than BDS). This compares packet names and counts, plus the byte
checks in the golden tests; it does not compare every field.

### What the game rules do (honestly)

All 39 rules are replicated, so the client sees BDS's defaults and reads the ones it handles itself (`showCoordinates`, ...).
Server side, **only eight are enforced**: `keepInventory` (death keeps the items), `fallDamage`, `naturalRegeneration`,
`doTileDrops` (a broken block gives no item; a broken chest still drops its contents), `doMobSpawning` (stops natural spawning),
`randomTickSpeed`, `doWeatherCycle` and `doFireTick` (an environment veto: fire neither spreads, burns out nor starts from lava or
lightning). `/gamerule <rule> [value]` shows or sets any of the 39; the other 31 change the replicated value and nothing else: `doDayLightCycle` (world time is `tick % 24000` with no
pause), `mobGriefing`, `pvp`, `drowningDamage`, `fireDamage`, `doImmediateRespawn`, ... have no server behaviour
behind them. Rules persist across restarts (stored in the wire encoding under key `gr:`); a stored rule this build does not know,
or whose type changed, is dropped with a warning that names it.

### Left as they were, on purpose

- `player_list` for the player themself: omitted deliberately (`PlayerVisibility.AnnounceJoin`: the joining client builds its local
  actor without it, and it would replay the skin to its owner).
- `level_event_generic` (sleep state: `ableToSleep`, `overworldPlayerCount`, `sleepingPlayerCount`) and `current_structure_feature`:
  world-dependent, and Zenith has no sleeping or structure detection to report.
- `server_to_client_handshake`: Zenith does not encrypt.
- `enable_commands` / operator for everyone: a development default; the new `/gamerule` command relies on it (commands are parsed
  as operator because there is no per-player permission yet).
- The extra `inventory_content` sends (8 vs 4): sent on spawn release and again when the client reports it is initialised; not
  removed because nothing here can show whether a real client needs the second one.
- `respawn` (1 vs 3) and `update_abilities` (1 vs 2): sequencing, unchanged.
- `start_game` scalar diffs below: unchanged.

## Phase 6: one join sequence, in BDS's order (ADR §190, 2026-11-29)

`Session/JoinSequence.cs` is now the one description of what a joining client is sent, stage by stage, in the capture's order. The world entry and the spawn release run on the loop. `JoinSequenceGoldenTests` runs a real join through the session host and checks that the packets Zenith sends, without the additions it declares, are the capture's 58 without the omissions it declares, in order and with the same counts.

What changed from the sections above:
- **Inventory and hotbar:** the four inventory windows and the hotbar go before crafting data, as in BDS, and only once: the spawn-release and client-ready resends are gone (8 → 4).
- **Spawn position:** sent right after the item registry.
- **Abilities and game rules:** adventure settings, abilities and game rules come before the biomes.
- **Health:** sent just before the spawn signal.
- **Recipe book:** follows the spawn signal.
- **Resource packs:** `resource_packs_info` says the packs need not be accepted, with template version `0.0.0`, as BDS does. "Refused" proceeds; "send packs" disconnects with a message.
- **Encoding:** the immutable packets are encoded once at boot.

Still declared differences:
- **Not sent by Zenith:** the encryption handshake, the sleep-state level event, the player's own player-list entry, the structure feature, and the respawn packets. BDS's second `update_abilities` follows that player-list entry, so Zenith sends it once.
- **Added by Zenith:** local actor data, attributes, the teleport, the weather, the chunk publisher and chunks, and the pack stack. The pack stack answers "have all packs"; the capture's client went straight to completed.

## `start_game` fields that differ

| Field | Zenith | BDS | Note |
|---|---|---|---|
| `gamerules` | `[]` | 39 entries | see above |
| `enable_commands` / `permission_level` | `true` / `member`, `operator` for a listed operator (ADR §211) | `false` / `member` (cheats off) | Zenith enables commands; the level follows the principal. |
| `block_pallette_checksum` | `0, 0` | real checksum | Zenith does not compute it. |
| `game_version` / `engine` | `1.26.62` | `*` / `1.26.63` | Zenith advertises .62 while the protocol is 2225. |
| `difficulty` | 0 (peaceful) | 1 (easy) | config |
| `achievements_disabled` | `false` | `true` | |
| `has_server_join_info`, `server_controlled_sound`, `rewind_history_size`, `limited_world_*`, `platform_broadcast_mode`, `xbox_live_broadcast_mode`, `enchantment_seed`, `seed`, `biome_name` | defaults/zero | filled | cosmetic or client-feature toggles; not individually checked |
| `entity_id` (unique id) | equals the runtime id (`2`) | distinct (`-42949672959`) | Zenith's unique and runtime ids are the same number. |
| `set_spawn_position` | same as BDS since ADR §209 | `spawn_type: player`, dimension 3, INT_MIN positions | BDS's encoding of "no player spawn point"; the world spawn travels in StartGame. Pinned by `JoinSmallPacketsBdsGoldenTests`. |
| `network_settings.compression_threshold` | 256 | 1 | config |
| `chunk_radius_update` | 4 | 10 | config |

## Sequence differences

- Zenith sends `inventory_content` **8** times (BDS 4), `update_abilities` once (BDS twice) and `respawn` once (BDS three times:
  searching, searching, ready). The extra inventory contents are probably the two sends added for spawn and for the first
  tick; harmless but unexplained.
- BDS interleaves `player_list`, `sync_world_clocks`, `voxel_shapes` before `start_game`; Zenith sends `jigsaw_structure_data`
  then `start_game` directly.

## What Zenith does at join that BDS does not

- (Removed.) It used to spawn a **showcase of mobs around the first player at join**; in this capture the idle bot was killed by
  the zombie 3 s after spawn. That development scaffold no longer exists: no mob exists until something spawns it.
- It drops floor items (`add_item_entity`, stone and dirt stacks of 64) at the spawn point.

## Not covered

Chunk contents and terrain, entity metadata, movement, every packet after the first 8 s, and anything a real client does with these
packets. The differences above say what Zenith leaves out; they do not say which omissions a client visibly tolerates.

## Since ADR §201

StartGame carries BDS's 98 data-driven block definitions, taken from the capture (`data/join/start_game_blocks.nbt`) and equal to it byte for byte. `ServerBlockStateChecksum` (0) and server-authoritative sound (off) still differ.
