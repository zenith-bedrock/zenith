# ADR §178 — Block entities share one resident and persisted store

> Part of the [decision log](README.md). Code and docs cite this record as `ADR §178`. Written after the fact (plan 005 phase F, `455aee8`) by plan 006 step 0.

**Context:** Chests had their own per-cell store over the column's block entities (§167). The brewing stand (phase H) needed the same load, save, evict and drop-on-break life cycle.

**Choice:** `BlockEntityStore<T>` (`World/BlockEntityStore.cs`) wraps the column's block entities for one type: `TryGet`, `Ensure`, `TryRemove`, `MarkDirty`. The chest store delegates to it and `BrewingStandEntity` uses it. Block entities persist inside the column blob; there is no separate storage key. Marking dirty is a flag: the residency sweep (every 1200 ticks by default) and eviction encode the column at most once.

**Why:** The column already owns persistence and eviction (it refuses to evict with an open container), so a typed view over it is enough; a separate store would need its own consistency with the column.

**Invariants:** Chest tests unchanged; brewing stand contents survive a reload and drop on break (`PotionsAndBrewingTests`).

**Non-goals:** A ticking block-entity registry in this step.

**Deferred — known debt:** The store unifies storage but not behaviour. Opening, slot validation, viewers and dropping are still `if (chest) ... else if (brewing stand)` in `BlockEditSystem`, `ContainerSessions`, `PlayerWindows`, `InventorySlotResolver` and `StackRequestApplier`, and `BrewingStandSystem` finds stands by scanning every loaded column each tick. Plan 006 step 3 adds a block-container contract before the furnace.

**Verification:** Chest and brewing tests. No real-client run.

**Status (November 2026):** Shipped. `World/BlockEntityStore.cs`, `World/BlockEntity.cs`.
