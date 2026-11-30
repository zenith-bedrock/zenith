# ADR §201 — StartGame sends BDS's data-driven block definitions

> Part of the [decision log](README.md). Code and docs cite this record as `ADR §201`. The first fidelity step after phase 8: the base follows BDS.

**Context:** ADR §195's golden test decoded the BDS 1.26.63.1 StartGame. BDS defines 98 data-driven vanilla blocks in it, for example `minecraft:light_gray_concrete_stairs`, each with its component properties as network NBT (about 72 KB). Zenith sent an empty list, so a client got those blocks' definitions from BDS but not from Zenith.

**Choice:**
- **`bedrock-data join-data` extracts the definitions** from the capture's StartGame (`009_start_game.bin`) into `data/join/start_game_blocks.nbt`, listed in the manifest with its source and sha256. The file holds one network-NBT compound `{blocks: [{name, properties}]}` in BDS's order, and the properties are kept as BDS sent them.
- **`JoinData` loads them at boot** (`StartGameBlocks`), and the world entry passes them to `StartGame.Blocks`. They are the same for every player, like the rest of the join data (ADR §185).

**Why:** The base follows BDS. These blocks are vanilla; BDS describes them to the client in StartGame, and a client that never receives a definition is left with whatever its own build assumes. Taking them from the capture keeps them reproducible (`refresh`) and identical to BDS, as ADRs §185 and §186 require for every other piece of vanilla data.

**Invariants:**
- `StartGameBdsGoldenTests.Zenith_sends_the_data_driven_block_definitions_BDS_sends`: Zenith's definitions equal the capture's in names, order and NBT bytes.
- `bedrock-data refresh --check` reproduces the file.

**Non-goals:**
- `ServerBlockStateChecksum`, which BDS fills and Zenith leaves at 0.
- Server-authoritative sound.

Both are separate StartGame differences, still listed in `docs/bds-differential-join.md`.

**Deferred:** None.

**Verification:**
- The full suite.
- The Cinnabar probe through the installed core, against the new StartGame: the terrain route, `--containers` and `--drop` all pass (`docs/cinnabar-interoperability.md`).

What this does not show: how the rendered client draws these 98 blocks.

**Status (November 2026):** Shipped. `Packets/JoinData.cs`, `Protocol/WorldProtocol.cs`, `Session/JoinSequence.cs`, `data/join/start_game_blocks.nbt`, `data/manifest.json`, `tools/bedrock-data/Commands/JoinDataCommand.cs`, `zenith.Tests/StartGameBdsGoldenTests.cs`.
