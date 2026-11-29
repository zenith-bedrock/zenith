# ADR §185 — Vanilla data for protocol 2225: derived, verified against BDS, modelled, and saved by name

> Part of the [decision log](README.md). Code and docs cite this record as `ADR §185`. Phase 3 of `plans/codebase-diagnosis-2026-11-28.md` (S3).

**Context:** Measured on `bfca2e5` (diagnosis S3):
- The server speaks protocol 2225 / 1.26.62, but the block palette, item palette, creative items, biome body and jigsaw data were built for 2193 / 1.26.52. The item palette is missing four items the 2225 BDS registers and 82 items have different numeric ids.
- Eight join packets were replayed byte for byte from a capture (`StaticDataPacket`), with no model behind them; the biome and jigsaw bodies were opaque blobs loaded in type initializers; the jigsaw blob came from a third-party 2193 dataset.
- `data/manifest.json` covered five files, was partly hand-edited, and was never checked at boot.
- Saved inventories and container block entities store an item's **numeric network id** (`SlotBlob`), so any change of the item palette silently turns saved items into other items.

**Choice:**
- **Saved items are identified by name.** `SlotBlob` v6 writes an item stack's identifier string; block stacks keep the block network hash (FNV of name and states, stable across versions while the state is unchanged). Blobs v1–v5 are read through the frozen 2193 item table (`data/legacy/item_ids_2193.json`, id → name, derived from the 2193 palette before it was replaced) and resolved to the current palette by name. A legacy id whose name the current palette does not have makes the blob unreadable, which the callers already treat as corrupt; for 2193 → 2225 no item was removed. Decision of the user, 2026-11-28.
- **The 2225 BDS is the source; its captured join is the oracle.** Item palette (with component NBT) and creative content are regenerated from the decoded 2225 captures in `bds-reference/out` (BDS 1.26.63.1). Every captured join packet is either built from a typed model whose encoded bytes a golden test compares with the capture, or built from Zenith's own state (StartGame, inventory, chunks). No packet is replayed opaquely. Packets whose content is NBT (jigsaw structure data, entity identifiers, entity properties) are modelled as NBT trees; the others (biome definitions, voxel shapes, camera and aim-assist presets, camera spline, player fog, trim data) as typed records.
- **The block palette stays the 1.26.52 export and is verified against 2225.** Classic block states exist only in the BDS executable; regenerating them needs the Endstone plugin, which the user chose not to install. Instead, every block state the 2225 creative capture uses must hash to a state in the palette (test), and the manifest records the palette's real provenance. The user allowed running the local BDS for captures.
- **One manifest, checked at boot.** `data/manifest.json` lists every embedded data file with its sha256, game version, protocol and source (capture file, BDS pack path, third-party dataset with licence, or `hand-authored` with a reason). `ServerResources.Load` verifies the hashes and refuses to start if a file built for another protocol is used as a 2225 file. A test fails if an embedded data file has no entry.

**Why:**
- Saving by name is what vanilla does (item names in NBT) and what PocketMine and Dragonfly do; numeric network ids are a wire detail that changes with every version.
- A typed model checked byte for byte against the capture keeps BDS as the oracle (as `recipes --verify` already does) while the server understands what it sends; Falcon builds every join packet from typed data and caches the encoded bytes (diagnosis S3).
- Hashing creative block states is the strongest check available without the Endstone export.

**Invariants:** Tests: v6 round trip by name; v1–v5 blobs migrate through the 2193 table; golden equality for ItemRegistry, CreativeContent, BiomeDefinitionList, JigsawStructureData, AvailableActorIdentifiers, SyncActorProperty, VoxelShapes, CameraPresets, CameraAimAssistPresets, CameraSpline, PlayerFog and TrimData against the 2225 capture; every creative block state is in the palette; every embedded data file is in the manifest; boot refuses a protocol mismatch.

**Non-goals:** Regenerating the classic block palette (needs Endstone); generating the Zenith-shaped gameplay tables (loot, spawns, biome tags, tools, armor) from the packs, which is diagnosis phase 4.

**Deferred:** None.

**Verification:** Full suite and Benchmarks build.

**Status (November 2026):** Proposed.
