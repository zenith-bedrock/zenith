# ADR §202 — ZLDB never deletes, replays or rewrites what it cannot identify

> Part of the [decision log](README.md). Code and docs cite this record as `ADR §202`. Phase 9a of `plans/fidelity-2026-11-30.md`: storage never loses data.

**Context:** The persistence audit (phase 9) found, and reading `libs/leveldb/DB.cs` confirmed, four ways the store destroyed data on open:
- **Unidentified tables were deleted.** A table whose footer magic or version did not match was skipped as "foreign residue" (`Table.TryOpen` returned false). `RemoveOrphanFiles` then deleted every `.ldb` outside the live set. One flipped byte in a footer deleted the whole table.
- **A Mojang/BDS LevelDB was destroyed.** A `CURRENT` naming `MANIFEST-…` was treated as residue and reset to an empty ZLDB. The orphan pass then deleted BDS's tables, its log was replayed as ZLDB records and deleted, and `CURRENT` was overwritten. ADR §61 had said the opposite: never reinterpret, warn loudly. A test (`Open_still_resets_empty_for_a_non_ZLDB_shaped_missing_CURRENT_target`) pinned the destructive behaviour.
- **An unsynced `CURRENT` could wipe the world.** `CURRENT` was written with `File.WriteAllLines` and renamed without an fsync. After a power loss it could be empty. A missing or empty `CURRENT` opened 0 tables (with `CreateIfMissing`), and the orphan pass then deleted every table. `DB.Repair` went through the same path, so it lost them too.
- **WAL corruption left no trace.** It was reported only through `OnCorruption`, which Zenith never wired, and the damaged log was deleted after the replay.

**Choice:**
- **A foreign database is refused before anything is written.** That means a `MANIFEST-*` file, or a `CURRENT` naming one. Repair refuses it too. Importing a BDS world stays a converter's job (ADR §61).
- **A table `CURRENT` lists must open as ZLDB.** If it does not, open throws `InvalidDataException` and leaves the file in place. Only `DB.Repair`, which an operator runs explicitly, may drop it.
- **A missing or empty `CURRENT` over existing tables is refused.** `DB.Repair` adopts every table with an intact ZLDB footer, oldest number first, so the data comes back.
- **Only a file with a ZLDB footer (`Table.HasZldbFooter`) is ever deleted as an orphan.**
- **`CURRENT.tmp` is flushed to disk before the rename publishes it.** The directory itself is still not fsynced (ADR §168).
- **A log that stopped replay on corruption is kept as `.corrupt`.** The server wires `OnCorruption` to its error log ("World storage: …").

**Why:** A store's first duty is not to destroy what it holds. "Skip and clean up" is fine for files ZLDB wrote and can prove it wrote. For anything else it turns an unrecognised byte into data loss. Google's LevelDB syncs `CURRENT` (`SetCurrentFile`) and refuses to start on a missing one. BDS worlds use that format, so they must be refused, not reformatted.

**Invariants:** `NoDataLossTests`:
- a BDS-shaped `db/` is refused by open and by repair, and is left byte for byte as it was;
- an empty `CURRENT` over tables is refused with no table deleted, and repair brings every key back;
- a missing `CURRENT` is refused;
- a listed table with a damaged footer is an error and is not deleted;
- an unlisted non-ZLDB `.ldb` is never deleted;
- a corrupt log is reported and kept as `.corrupt`.

`Open_refuses_a_CURRENT_that_names_a_Mojang_MANIFEST` replaces the test that pinned the old reset.

**Non-goals:**
- Fsyncing the directory (ADR §168).
- A BDS reader or converter (ADR §61, phase 9f).
- What the world and player layers do with records they cannot decode (ADR §203).

**Deferred:** None.

**Verification:** Full suite (leveldb.Tests 94 tests).

**Status (November 2026):** Shipped. `libs/leveldb/{DB,Table}.cs`, `libs/leveldb.Tests/{NoDataLossTests,LevelDbEdgeCaseTests}.cs`, `src/zenith/World/{LevelDbRecordStore,LevelDbChunkStorage}.cs`, `src/zenith/Server/ZenithServer.cs`.
