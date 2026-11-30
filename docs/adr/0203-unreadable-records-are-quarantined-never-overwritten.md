# ADR §203 — A record the server cannot read in full is quarantined, never overwritten

> Part of the [decision log](README.md). Code and docs cite this record as `ADR §203`. Phase 9a of `plans/fidelity-2026-11-30.md`, after ADR §202 (the store itself).

**Context:** The persistence audit found, and the code confirmed, that the world and player layers turned an unreadable record into lost data.
- **Columns.** `ColumnCodec.Decode` threw on any block key the palette lacked. `World.BuildColumn` then logged a warning and regenerated the column from the seed, and the first edit wrote the regenerated column over the player's builds. Bedrock renames block states between versions, so a protocol bump could do this silently. A block entity of an unknown type was dropped without a trace. `FormatException` and other decode errors escaped the regenerate path entirely.
- **Players.** `SlotBlob` rejected a whole inventory when one item name was unknown. Login treated that as "no inventory" and handed out the starter bag, which the next save wrote over the original. A player record failing its checks was discarded the same way.
- **The write-behind worker.** Its thread had no catch, so a disk-full or I/O error killed the process with every pending write.

**Choice:**
- **Quarantine.** `RecordKind.Quarantine` (0x20) keys a copy of a record by the FNV-1a 64 hash of its key. `RecordQuarantine.Keep` stores the original key and the original bytes, once: the first copy is never replaced. A later build or an upgrade tool can recover them (`TryUnpack`).
- **Columns keep what they can.** A block key the palette lacks decodes as `minecraft:unknown`, the placeholder vanilla uses; an unknown block entity type or falling block is left out. Each is reported, the original bytes are quarantined, and the rest of the column is loaded. A column that cannot be decoded at all (now any decode exception, not only `InvalidDataException`) is quarantined before it is regenerated.
- **Inventories keep what they can.** An unknown item empties only its own slot, in the current format and in the migration of the older ones.
- **A player record that did not load exactly is quarantined first.** "Exactly" means it re-encodes to the same bytes. This one check covers an unknown item, a migrated older format (kept once, next to its upgrade) and a failed check, without listing each case. `PlayerPersistence` logs it.
- **The write-behind worker survives a failing store.** It reports the failure, keeps every record pending (the store throws before anything is removed), backs off up to 30 s and retries. `WriteFailures` counts the failures. The server's storage log receives both these reports and the log-corruption reports of ADR §202.

**Why:**
- Losing a player's builds or inventory is the worst thing a server can do, and the old code did it on the most ordinary event, a version upgrade.
- Dragonfly runs a block-state upgrader on decode. Zenith has none yet; quarantine plus a placeholder keeps everything recoverable until it has one.
- Re-encoding to compare is a cheap, general test that a load lost nothing, and it does not need to enumerate failure modes.

**Invariants:** `RecordQuarantineTests`:
- a column with an unknown block keeps the other blocks, shows `minecraft:unknown`, and quarantines the original bytes;
- an unreadable column is quarantined before regeneration;
- an inventory with an unknown item keeps its other slots and quarantines the original;
- a record that loads exactly is not quarantined;
- the write-behind worker survives two failed writes and then writes the record.

**Non-goals:**
- A block-state upgrader. It belongs to the storage format work (phase 9f); this record keeps the data until it exists.
- Tooling to list or restore quarantined records.

**Deferred:** None.

**Verification:** Full suite.

**Status (November 2026):** Shipped. `World/{RecordKey,RecordQuarantine,ColumnCodec,World,PlayerPersistence,SlotBlob,WriteBehindStorage,LevelDbChunkStorage}.cs`, `zenith.Tests/RecordQuarantineTests.cs`.
