# ADR §183 — The network thread decodes and hands over; the game loop decides, replies and announces

> Part of the [decision log](README.md). Code and docs cite this record as `ADR §183`. Phase 1 of `plans/codebase-diagnosis-2026-11-28.md` (S1, S6, S7).

**Context:** Measured on `b59590d` (`plans/codebase-diagnosis-2026-11-28.md`, S1, S6, S7):
- Inventory handlers resynced a rejected request on the receive thread (`ResyncActiveInventoryView`), reading `Player.Inventory`, the open chest and brewing stand, and writing the per-session stack-id `Dictionary` that the game loop also writes. The resync could also reach the client ahead of the replies to earlier, still-queued requests.
- The use-item path (open a container, place a block, slab merge, till, bucket, throwable, food), the held-stack check before attack/interact/release, `MobEquipment`, the legacy drop and the dig timing all read the world and the inventory on the receive thread and decided there.
- Player lifecycle flags (`IsSpawning`, `IsInGame`) were written from session-handler `OnEnable`/`OnDisable`, which ran on whichever thread switched the handler: the receive thread for login and resource packs, the game loop for spawn. `HandleClose` announced the departure to peers, cleared `IsInGame` and published `PlayerQuitEvent` on the receive thread while the loop could be announcing that same player's arrival, which can leave a peer with a ghost player.
- A malformed packet escaped `NetworkSession.HandleDataPacket` into the transport ("Error receiving datagram"), dropping the rest of the batch with the session still up.
- `RakNetSession.Close` used a plain `bool` from three threads, and the output-backlog disconnect called the game's close listener while holding the session lock.
- The pre-spawn stream acquired residency for its whole square but the quit path released only published columns, so an aborted join leaked viewers forever.
- `World.GetBlock` and the other column accessors loaded or generated a missing column synchronously, from any thread including the game loop.

**Choice:**
- **Handlers decode, check the shape and hand over.** A session handler may read immutable catalogs and scalars of its own player, and may call the handoff APIs that exist for it (`Player.Intents.Submit*`, `PlayerWindows.SubmitWindowIntent` and `TryGetInventoryAdmissionSession`, `PlayerDig.Submit*` and its provisional-authorization reads). It never calls `session.Protocol.Inventory`, never reads `Player.Inventory`, never reads `World`, and never fans out to peers. A source test fails the build otherwise.
- **Rejections are requests too.** A request the handler refuses is queued in the same per-player FIFO as accepted requests (`PlayerWindows`), so the loop answers it with the error and the resync in request order. Rejections have their own small cap; a client that overflows it is disconnected with a message instead of being left waiting for a reply.
- **Claims are checked by the owner.** The held-stack claim carried by `UseItem`, `UseItemOnActor`, `ItemRelease` and `MobEquipment`, and the legacy drop's slot claims, travel inside the intent and are checked on the loop against the inventory and the stack ids the loop advertised. The loop sets the selected hotbar slot or resyncs.
- **Item use is interpreted on the loop.** The handler queues one raw use intent (action, cell, face, slot, clicked block, click height, held claim, the packet's sneak bit). One loop step resolves it into the existing block-edit, bucket, item-use, eat and window intents before the systems that consume them run in the same tick.
- **Dig timing is computed on the loop.** A dig start carries the cell and the tick; the dig system computes the break time from the authoritative block and held item.
- **The loop owns the player's place in the world.** `IsSpawning`, `IsInGame` and the arrival/departure announcements are written only on the loop. Session handlers have no lifecycle hooks; switching handler is one atomic reference swap that carries no gameplay state. On close the receive thread stops the transport work, removes the player from the online registry and queues one departure; the loop then releases containers, persists, announces the departure to peers, clears `IsInGame` and publishes `PlayerQuitEvent` and `PlayerLeftWorld`. Skin and emote relays run on the loop.
- **One inbound exception boundary.** `NetworkSession` catches a failure while handling one packet, logs the packet id, the handler and the player, and disconnects that client with a message.
- **Transport close is atomic and calls out without a lock.** `RakNetSession.Close` claims the close with `Interlocked`; a disconnect decided while holding the session lock runs the close listener after the lock is released.
- **Whoever acquires residency releases it.** The pre-spawn publication releases every column it acquired and did not publish on each terminal path.
- **The game loop reads only resident columns.** Gameplay uses the resident-only accessors; a missing column is the edge of what is known, with one rule per use: collision treats it as solid, support treats it as present (nothing falls or pops off), placement and interaction refuse. Loading a column is an explicit operation that the loop may not call.

**Why:**
- The rules already said the network never mutates gameplay state (`ARCHITECTURE.md`, `AGENTS.md`); the code had drifted, mostly through helpers whose names sounded read-only. A source test is the cheapest guard that does not depend on remembering.
- Keeping a separate rejection channel would break request order; giving rejections the stack cap would leave the client waiting for a reply that never comes.
- Running the use-item tree on the loop costs at most one tick of latency, which every other input already pays (movement, edits, inventory requests). It is also what plan 006 step 3 asks for ("no world reads on the session thread"); the item-capability dispatch itself stays for that step.
- References: Falcon runs inventory requests inside its server tick on a copy of the inventory (`ItemStackRequestHandler.cpp`); Dragonfly decodes on the connection goroutine and applies inside the world transaction; PocketMine's `World::getBlockAt` returns air for an unloaded chunk and its liquids and entities do not tick there. BDS only ticks loaded chunks. Dragonfly loads a missing chunk synchronously from its provider; Zenith takes the PocketMine/BDS side because a generation stall on the 20 TPS loop is what this record removes.

**Invariants:**
- `SessionHandlerOwnershipTests`: no file under `Session/Handler/` contains `Protocol.Inventory`, `.Inventory.`, `Context.World`, `PlayerVisibility.`, `PeerRelay.` or `SnapshotOnline`.
- Debug builds assert the game-loop thread in `InventoryNetIds` and in the loading column accessors while a game loop is running.
- Tests: rejection order, departure ordering against a same-tick spawn, inbound boundary, residency released after an aborted join, RakNet close fires once, resident-only reads at a column edge.

**Non-goals:** Moving command execution (it returns feedback and queues entity work, ADR §100); modelling the join sequence (diagnosis S8); the container contract (plan 006 step 3).

**Deferred:** None.

**Verification:** Full suite and Benchmarks build. No real-client run.

**Status (November 2026):** Proposed.
