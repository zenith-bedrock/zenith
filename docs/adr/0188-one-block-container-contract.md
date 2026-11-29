# ADR §188 — One block-container contract, window ids per open, stack ids that follow the stack

> Part of the [decision log](README.md). Code and docs cite this record as `ADR §188`. Phase 5 of `plans/codebase-diagnosis-2026-11-28.md` (S2, S9; plan 006 step 3 expanded).

**Context:** Measured at `301c82e` (diagnosis S2, S9):
- Chest, crafting table and brewing stand are separate special cases in `ContainerSessions`, `PlayerWindows`, `OpenContainerSession`, `InventoryWindowIntent`, `InventorySlotResolver`, `InventorySlots`, `InventoryContainerMap`, `StackRequestApplier`, `InventoryResync`, `BlockEditSystem`, `ChestLidFanout`, `PlayerDamage`, `InventorySystem`, the inventory session handler and one port method per container. Phase 2 made chest viewers and chest breaking behave; the rest still differs per container: breaking a crafting table changes nothing for the player using it, dying releases only a chest, and a new container means touching all of these files.
- Window ids are fixed per container type (2, 3, 4).
- The craft result slot accepts items placed into it.
- Stack network ids are reminted on every count change and every id `<= 0` is accepted, so fast clicking is refused and nothing is protected.
- A block stack is whatever runtime id the caller passed; callers normalise it by hand in six places, and "empty" has three spellings.

**Choice:**
- **`IBlockContainer`** is what a player can have open on a block: its kind and window type, the cells it covers, its slots with per-slot accept rules, capacity and take-only flags, snapshot and restore, its wire container ids, what to send when it opens and when its content changes, its viewers' lifecycle (a chest's lid), whether its block is still there, and what falls out when it breaks. Chest (single and double), crafting table (no slots: its 3×3 grid is the player's own) and brewing stand implement it; `BlockContainers` resolves the container of a block cell from its family, in one place.
- **One open path, one close path.** Opening is one window intent for a block cell; the tick re-checks that the block is still that container and within reach, judges access, allocates the window id and asks the container what to send. Closing (by the client, by withdrawn access, by death, by disconnect, by the block breaking) goes through one routine that releases the viewer and tells the client. Breaking any container closes every viewer's window. Viewers are the online players whose open session covers the container.
- **The open container's slots are one slot area.** `InventorySlotArea.OpenContainer` addresses the open container's own indices; the brewing stand's wire containers map onto them, and a request naming a wire container the open container does not have is refused. The request snapshot, the rollback, the resync and the fan-out to the other viewers are generic.
- **Window ids are allocated per open**, 1 to 99 and around, when the open is queued (so the admission projection and the tick agree); the player inventory keeps window 0.
- **Result slots are take-only.** The craft result (and later the furnace output) refuses anything placed into it.
- **Stack network ids follow the stack** (5b): per session and per slot, an id is minted when a slot gets a new kind of stack, kept while only its count changes, and cleared when it empties; each change remembers the request that made it. A positive client id must equal the slot's id, a negative one must equal the request id that last changed the slot (the client's pipelined reference, as PocketMine resolves it), and 0 means an empty slot. Two pipelined takes from one stack both succeed. The ids stay per session rather than on the stored slot: every viewer of a shared container is sent its content after each change, so each session's ids describe what that client was last told.
- **A block stack is normalised by construction and there is one empty value** (5c): `StackId.FromBlock` maps a block state to its item form, the manual calls go, and `StackId.Empty` is the only empty identity.
- **The furnace is one container, one ticking rule and data** (5d).

**Why:** PocketMine gives every block container an inventory object with viewers and fans slot changes out to them; Dragonfly does the same, and both close every viewer when the block breaks. Falcon validates a request against a copy and commits at the end, which `StackRequestApplier` already does. Fixed window ids are a Zenith shortcut no reference uses; vanilla allocates them per open.

**Invariants:** Tests: two viewers on any container see each other's changes; breaking a chest, a double chest half, a crafting table or a brewing stand closes every viewer's window; an open whose block changed or is out of reach is refused on the tick; window ids differ between consecutive opens; placing into the craft result is refused; a request naming another container's wire id is refused; two pipelined takes succeed; a stale positive id is refused; conservation across the container, both players and the floor.

**Non-goals:** Barrels, hoppers, shulkers and anvils (each is now one implementation); the block-behaviour registry for non-container blocks and the single item-use dispatch of plan 006 step 3.

**Deferred:** None.

**Verification:** Full suite and Benchmarks build. A real-client check in Cinnabar needs the user's approval and is asked for at the end of the phase.

**Status (November 2026):** Proposed.
