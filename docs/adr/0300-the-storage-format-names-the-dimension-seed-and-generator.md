# ADR §300 — The storage format names the dimension, a 64-bit seed and a generator version

> Part of the [decision log](README.md). Code and docs cite this record as `ADR §300`. Step 9f of `plans/fidelity-2026-11-30.md`: the storage format can grow.

**Context:** The phase 9 persistence audit listed, as HIGH, four things the world format could not say (finding 6):
- **No dimension in a column key or in the player data.** `RecordKey.Column` was the kind byte and the chunk's x and z. A Nether column at (3, −2) would have had the overworld's key. `PlayerDataBlob` v3 held a position but not which dimension it was in.
- **The seed was an `int`.** BDS's level seed is an int64 (`RandomSeed` in `level.dat`, the `seed` field of StartGame).
- **No generator version.** Generated terrain is not stored (ADR §45): an unedited column is generated again from the seed whenever it is read. A change to the generator would therefore reshape every unedited column of every existing world, next to the edited columns, which keep the old shape.
- **Actors are not persisted, and a BDS world cannot be imported (ADR §61).**

BDS's LevelDB key for a chunk record is the chunk's x and z as little-endian int32s, then the dimension as an int32 **only when it is not the overworld**, then a tag byte (and the sub-chunk index for sub-chunk records). Dragonfly's `mcdb.index` writes the same key: 8 bytes for the overworld, 12 for the others.

**Choice:**
- **A column key carries its dimension the way BDS's does.** `RecordKey.Column(coord, dimension)`:
  - the overworld (0) keeps the 9-byte key it always had: the kind byte, then x and z, big-endian with the sign bit flipped (ADR §168);
  - any other dimension appends its id as a big-endian uint32, after x and z, as BDS appends its int32 after them.

  Zenith keeps its own byte order and kind byte (ADR §61: the schema is Zenith's, not Mojang's); what it takes from BDS is the shape: the dimension is part of the address, omitted for the overworld. The ids are BDS's (`DimensionId`: 0, 1, 2).
- **Existing worlds need no column migration.** Every column a Zenith world has stored is an overworld column, and its key is already the overworld key. Nothing is rewritten, so nothing can be lost.
- **The world identity is a new record, and the old one is left alone.** `RecordKind.WorldIdentity` (0x13) holds a format byte (1), the seed as a little-endian int64, the generator version (7-bit int) and the terrain mode (UTF-8). On open:
  - if it exists, it is the world's identity;
  - else, if the legacy `WorldMetadata` record (0x10: int32 seed, terrain) exists, its seed is widened to int64, its generator version is 1 (the only generator that ever wrote one), and the new record is written. The legacy record stays where it is, untouched (ADR §202, §203: never delete or overwrite what was stored);
  - else the world is new: the configured identity, with this build's current generator version, is committed.
- **`world.seed` is an int64**, as BDS's. A configured seed that differs from the committed one is still a warning, never applied (ADR §108). A different generator version is not a mismatch: the world keeps the version it was created with.
- **The generator version picks the generator.** `TerrainProviders.Create(terrain, seed, generatorVersion)` builds the generator a world was created with. This build knows version 1. A world whose version this build does not know refuses to start, with a message naming both versions, instead of generating its unedited columns with another algorithm. A later terrain change (9g) adds a version and keeps the older ones for the worlds that use them.
- **Generator 1 reads the low 32 bits of the seed**, as it always has: FastNoiseLite takes an `int` seed, and every world generator 1 made had an `int` seed, so their terrain is unchanged. A later version may use all 64 bits.
- **Player data v4 adds the dimension** (int32 after the v3 fields). A v1–v3 record loads as the overworld. A dimension other than 0, 1 or 2 fails the record's checks, and a record that does not load exactly is quarantined before the next save, as for any other check (ADR §203). A v3 record that loads is re-saved as v4 at the player's next save; it is not quarantined, because the only change is the added field.

**Why:**
- The Nether and the End need their own columns and players need to come back in the dimension they left; both need the dimension in the address.
- Taking BDS's shape (overworld implicit, dimension appended) is the cheapest migration: none.
- Keeping the old identity record unread-but-present costs nine bytes and keeps the rule "the store never rewrites what it cannot prove it may".
- A generator version is what lets the terrain work (9g) change the generator without reshaping existing worlds.

**Invariants:**
- `StorageFormatTests`:
  - an overworld column key is byte for byte the key the previous format wrote; a Nether and an End key are 13 bytes ending in the dimension; the three keys of one (x, z) differ;
  - within one dimension, key order is still world order;
  - a world with only the legacy identity record opens with its seed and generator version 1, writes the new record, and keeps the legacy bytes unchanged;
  - an int64 seed beyond the int32 range round-trips;
  - a world whose generator version is unknown refuses to start, and one with a different configured seed keeps its own;
  - player data v4 round-trips the dimension; v3 loads as the overworld; an unknown dimension fails the checks.
- Existing `WorldIdentityTests`, `RecordKeyTests` and `PlayerDataBlobTests` pass unchanged.

**Non-goals:**
- **Actor records.** Mobs, items and orbs are not persisted today (finding 6), and travel between dimensions (ADR §301–§303) does not need them: a player is saved with its dimension, and the mobs of a dimension stay in memory as they do now. Persisting actors needs an actor codec and a rule for which column owns an actor that crosses a border; it is in the terrain plan's remaining list (`plans/terrain-2026-12-01.md`).
- **The BDS world import (ADR §61).** With the dimension in the key, the key mapping is straightforward, but the rest is not: reading a BDS `db/` needs a Google LevelDB reader (MANIFEST, log and table formats, with BDS's zlib-raw compression), a decoder for sub-chunk formats 1, 8 and 9 with their block-state NBT palettes, 3D biome records, block-entity NBT for each container type Zenith models, and a block-state upgrader for worlds saved by older versions (ADR §203 names it as missing). Each is its own step with tests against real BDS files; none is done here. It is in the plan's remaining list.
- **3D biomes in the stored column.** The column codec keeps one biome per column; 3D biomes belong to the terrain work (9g), which writes them.

**Deferred:** None.

**Verification:** `build/check.sh --full`.

**Status (December 2026):** Shipped. `World/{RecordKey,IChunkStorage,WorldIdentity,TerrainProviders,PlayerDataBlob,PlayerPersistence,World}.cs`, `Server/{ServerConfig,ZenithServer}.cs`, `schemas/zenith.schema.json`, `zenith.Tests/StorageFormatTests.cs`.
