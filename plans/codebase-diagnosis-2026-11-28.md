# Codebase diagnosis — what stops Zenith growing healthily (2026-11-28)

- Status: IN PROGRESS. Phase 1 (S1, S6, S7) done under ADR §183 and phase 2 (S5) under ADR §184, each approved by the user; see "Progress". The other phases start only after the user agrees on each.
- Line numbers below describe the base commit; phase 1 moved several of the cited lines (handlers, `NetworkSession`, `World`).
- Base commit: `b59590d` (plan 006 step 1, ADR §182), on `develop`. Every `file:line` below was re-read at that commit. A second session was editing the tree while this was written, so treat line numbers as approximate once later commits land.
- References used (read-only): `falcon-reference` (`7c52bda3`, LGPL-3.0, studied, not copied), `bds-reference` (BDS 1.26.63.1 install plus decoded captures in `out/`), `essential-reference` (PocketMine), `dragonfly-reference`, `mojang-protocol-docs`.
- Scope of the claim: these are the problems I could confirm by reading code and data. Zenith was **not** run against a real client for this document, and passing tests are not taken as proof that anything works.

## How to read this

The findings are ordered by severity: first what corrupts state or loses items, then what makes every feature harder (the data pipeline and hand-written vanilla tables), then structure and DX. Each finding has evidence, why it hurts growth/DX, the proposed fix and, where useful, what the references do. "Plan 006" means `plans/006-architecture-realignment.md`; the section "Plan 006: what it covers, what is wrong, what is missing" says how this diagnosis relates to it.

---

## S1 — CRITICAL: the network thread writes and reads authoritative state

`ARCHITECTURE.md` says the network thread never mutates gameplay state. The code breaks that rule in several places. These races cannot be found by single-threaded unit tests, and they fit the inventory/container bugs the user reports.

**Evidence**
- A rejected inventory request is resynced on the receive thread. The handlers call `ResyncActiveInventoryView` directly: `Session/Handler/InGameInventoryHandler.cs:74`, `:91`, `InGameInventoryHandler.StackRequests.cs:361`, `InGameInventoryHandler.Transactions.cs:33`, `:125`, `:153`, `:161`.
- That method (`Protocol/InventoryProtocol.cs:195-204`) reads `player.Inventory`, `player.Windows`, `World.Chests` and `World.BrewingStands`, and every slot it sends goes through `DescribeForWire` → `InventoryNetIds.Refresh` (`InventoryProtocol.cs:212-214`).
- `InventoryNetIds` keeps its state in two plain `Dictionary` fields (`Protocol/InventoryNetIds.cs:15-16`) that `Refresh` writes (`:33-48`). The game loop writes the same dictionaries through `SendItemStackResponseOk` / `SendInventoryContent`. Concurrent `Dictionary` writes can corrupt it, throw or loop forever; a stack net id can also be reminted under a request still waiting in the queue, so the client gets a resync **ahead** of the OK responses for earlier requests.
- The session state machine is switched from both threads: `LoginSessionHandler.cs:117` and `ResourcePacksSessionHandler.cs:99` on the network thread, `ChunkStreamSystem.cs:143` and `:335` on the game loop. `NetworkSession.SetHandler` (`Session/NetworkSession.cs:178-183`) is a plain field swap that runs `OnDisable`/`OnEnable` while the other thread may be inside the old handler's `HandleDataPacket` (`:475`).
- Departure is announced from the network thread: `HandleClose` calls `PlayerVisibility.AnnounceLeave` (`NetworkSession.cs:296-299`) while the loop runs `AnnounceJoin` (`ChunkStreamSystem.cs:138`). If B quits while A's spawn completes, A can be sent `AddPlayer(B)` after B's leave was skipped: a ghost player. Departure also has a second, loop-side path (`SubmitDeparture`, `NetworkSession.cs:320-324`), so it has two owners.
- `PeerRelay.RelaySkin` writes `subject.Session.Skin` on the network thread (`Session/PeerRelay.cs:24`); the loop reads it when it announces players.

**Why it hurts:** every handler author has to work out again which reads are safe, and the helper that breaks the rule has a read-only name. Nondeterministic bugs in inventory are the most expensive kind to chase.

**Fix**
- One rule, enforced: a handler decodes, checks the shape, and submits an intent. It never calls `session.Protocol.Inventory`, never reads `Player.Inventory`, `Player.Windows` or `World`.
- A rejection is an item in the same per-player FIFO as the requests (`PlayerWindows`), so the tick sends the error and the resync **in request order**.
- `InventoryNetIds` is loop-owned; add a debug-build thread assertion in it (and in `PlayerInventory`) so a violation fails a test instead of corrupting a dictionary.
- `SetHandler` runs only on the loop: the network thread posts the transition. `AnnounceLeave` and the skin relay move into the loop (the presence system already consumes departures).

**References:** Falcon runs every `ItemStackRequest` inside its server tick through one `ItemStackRequestHandler::execute` on a copy of the inventory, then commits or rejects as a whole (`Falcon.Server/src/World/Inventory/ItemStackRequestHandler.cpp`, around `1606-1687`). Dragonfly decodes on the connection goroutine and applies inventory changes inside the world transaction. Neither touches inventory from the decode path.

---

## S2 — CRITICAL: containers have no model of their own, and that is where the container bugs come from

There is no container abstraction. Chest, crafting table and brewing stand are each special cases spread over ~15 files, and they have drifted apart: the brewing stand does several things right that the chest and the crafting table do not.

**Evidence**
- **Other viewers of a chest are not updated.** After a chest edit only the actor gets the new content: `Gameplay/Inventory/StackRequestApplier.cs:97-98`. The brewing stand loops over its openers (`:99-107`). `ChestStore` already tracks openers. Per-session stack ids do not catch the drift, because player B's stale ids still match B's own last advertisement (`InventoryProtocol.cs:223-228`), so B's "take from slot 3" is applied to whatever is in slot 3 now: the player gets the wrong item and the UI desyncs.
- **Breaking a chest leaves the other viewers' window open.** `BlockEditSystem.cs:509-513` clears the server-side session but sends neither `EndOpenContainerSession` nor `SendContainerClose`. The brewing stand sends both (`:531-536`). Every later request from that viewer is rejected because the server thinks nothing is open.
- **Breaking a crafting table changes nothing.** `Blocks.IsCraftingTable` is used only on the session thread (`Session/Handler/InGameUseItemHandler.cs:163`); `IsAtCraftingTable` stays true, so 3×3 crafting keeps working after the table is gone.
- **Opening a chest or a crafting table is not re-checked on the tick.** `Gameplay/Inventory/ContainerSessions.cs:97-143` (chest) checks only the access policy and then `Chests.Ensure(...)`, which creates a storage cell even if the block is no longer a chest; `:145-163` (crafting table) checks nothing. The brewing stand re-checks the block and reach (`:166-168`). The "is it a chest" decision is taken on the network thread (`InGameUseItemHandler.cs:163`).
- **The craft result slot accepts items.** `InventorySlots.cs:159` accepts `CraftResult` as a destination, and `PlayerCraftUi.TrySetResult` accepts anything (`Player/PlayerCraftUi.cs:28-33`).
- **Window ids are fixed per type**, not allocated per open (`InventoryContainerMap.cs:35-38`), and are repeated in `PlayerWindows.ProjectWindow` and `ContainerSessions`. Wire container 7 (shared by barrel, hopper, shulker, dispenser in vanilla) is hard-mapped to "chest".
- **The stack network id model is advisory.** `InventoryNetIds.Refresh` mints a new id on every count change (`InventoryNetIds.cs:41-48`); vanilla keeps the id when a stack only shrinks, and the client pipelines requests using the ids it knows. Ids `<= 0` are always accepted (`InventoryProtocol.cs:225-226`). The result: no protection, and false rejections when the player clicks fast. A test pins this behaviour (`zenith.Tests/InventoryStackNetIdTests.cs:28`, `DescribeForWire_remints_when_count_changes`).
- **Adding a container means editing about 15 files**: `ContainerSessions`, `InventoryContainerMap`, `InventorySlots`, `StackRequestApplier`, `BlockEditSystem`, `InventorySlotReference`, `InventorySlotResolver`, `InventoryWindowIntent`, `OpenContainerSession`, `PlayerWindows`, `InventoryNetIds`, `InventoryProtocol`, two session handlers, `World`, plus one port method per container type (`Gameplay/Ports/ClientPorts.cs:127-134`).

**Why it hurts:** furnaces, barrels, hoppers, shulkers and anvils are all next on the roadmap, and each one would multiply these inconsistencies. Today the only container that behaves reasonably is the one written last.

**Fix (expands plan 006 step 3)**
- An `IBlockContainer` contract owns its slots and per-slot accept rules, its viewers, its wire mapping, snapshot/restore, sending its content to every viewer except the actor, and closing every viewer's window when the block goes away. Chest (single and double), crafting table and brewing stand all implement it; the furnace is then one implementation plus data.
- Window ids are allocated per open (1..99, as vanilla) in one place.
- Opening is re-validated on the tick (block family + reach) for every container.
- The stack net id lives on the stored slot: minted on creation or split, kept on decrement, cleared on empty. Every positive id is validated strictly and request-relative (negative) ids are resolved the way vanilla does. Replace the remint test with a behaviour test: two pipelined takes both succeed.
- Result slots are take-only.

**References:** Falcon's request handler runs actions against a copied inventory and checks invariants at the end of the request (exact craft consumption) before committing. PocketMine (`essential-reference`) gives every block container an `Inventory` object with a viewer set and fans out slot changes to every viewer; Dragonfly does the same with `inventory.Inventory` plus viewers. Both close all viewers when the block is broken.

---

## S3 — CRITICAL: the vanilla data comes from three game versions, through four mechanisms, and cannot be regenerated

This is the problem behind `data/join_static`. Capturing BDS data is not the problem by itself. The problems are that the captures are mixed across versions, some are replayed as bytes nobody parses, provenance is partly hand-edited, and there is no single command that rebuilds it all for the protocol the server speaks.

**Evidence**
- **Mixed versions.** The server speaks protocol 2225 / 1.26.62 (`Server/ServerIdentity.cs:19`), while `EmbeddedDataProtocolVersion = 2193` (`:26`) for the block palette, item palette, creative items, biome definitions and jigsaw data (`data/manifest.json:2-3`). `join_static/` and `recipes.json.gz` come from BDS 1.26.63.1. Item stack sizes and durability come from PrismarineJS minecraft-data 1.26.60. The lag is checked only in a test (`BedrockDataManifestTests.cs:19-20`), never at boot.
- **The item palette is stale for 2225.** `data/item_palette.json` has 2076 items, while the 1.26.63.1 capture (`bds-reference/out/item_registry.json`, `out/join/023_item_registry.bin`) has 2080. The palette is missing `icicle`, `ice_crystal`, `disc_press` and `frostbite_spawn_egg`, and 82 items have different numeric ids. Zenith sends its own `ItemRegistry`, so it is consistent with itself, but it is not what a 2225 BDS sends.
- **The jigsaw blob is stale and comes from a third party.** `data/jigsaw_structures_data.nbt` (sha `d15c97…`) is Axolotl-PM BedrockData for 2193 (`manifest.json:9-10`). The 1.26.63.1 capture `out/join/007_jigsaw_structure_data.bin` is different (sha `61b1f6…`; the 2225 data adds an `on_placed` key). Falcon sends this packet as **four empty lists** (`Falcon.Server/src/Network/Handler/LoginHandler.cpp:782-787`).
- **The biome blob is mislabelled.** `data/biome_definitions.bin` is byte-identical to the 2225 capture `out/join/033_biome_definition_list.bin` (both sha `6c444e…`), but is labelled 2193 (`Packets/BiomeDefinitionListBlob.cs:7`) and is checked only for being non-empty.
- **Opaque replays.** `Reference/JoinStaticData.cs:43-69` loads 24 captured packet bodies; eight kinds are sent byte for byte through `StaticDataPacket` (`Packets/StaticDataPacket.cs:9-21`, `Decode` is a no-op): `voxel_shapes`, 13 × `sync_entity_property`, `available_entity_identifiers`, `player_fog`, `camera_presets`, `camera_aim_assist_presets`, `camera_spline`, `trim_data` (sent from `ResourcePacksSessionHandler.cs:51`, `:72`, `:79`, `:86-90`). The server therefore tells the client about collision shapes, entity properties and the full entity list without having a model of any of them; Zenith's own collision (`Blocks.IsSolid`, `World/Shapes/*`) and the shapes the client receives come from different sources.
- **Four loading mechanisms:** the `join_static` manifest; standalone blobs in `static readonly byte[] Payload = Load()` type initializers (`BiomeDefinitionListBlob`, `JigsawStructureDataBlob`), which fail at the first join with `TypeInitializationException` rather than at boot; captured packets decoded for one field (`WorldClockRegistry.cs`, `GameRuleDefaults.cs`, `UnlockedRecipesPacket.cs:48-63`, whose result has no runtime caller); and the raw replay itself.
- **No regeneration.** `tools/bedrock-data` writes only the block palette, item palette, creative items, biome body, recipes, durability, stack sizes and join_static. The capture half of `import` lives outside the repo (its README says so). `ImportCommand.cs:74-80,108` rewrites `manifest.json` from scratch with four assets, so the shipped manifest's jigsaw entry was added by hand and a re-run silently drops it from the hash check. `join-static` takes `bedrock_version` and `protocol` from CLI flags (`JoinStaticCommand.cs:45-49`), so its hashes prove integrity, not provenance. `block_definitions.json` is produced by a **test** (`zenith.Tests/Generators/BlockDefinitionGenerator.cs:16`, from name heuristics) and then hand-edited.
- **Hand-authored or third-party files with no generator**, by their own `note` fields: `block_properties.json` (PocketMine table, LGPL-3.0), `loot_tables.json` (hand subset of the BDS pack), `mobs.json`, `spawns.json`, `effects.json`, `potions.json`, `biome_tags.json`, `entity_rules.json`, `brewing_recipes.json` (hand-normalized from BDS output).

**Why it hurts:** each protocol bump needs one person who knows an external bot, Endstone and a set of hand edits. A wrong blob fails silently on the client (an empty sky, missing items), not at boot. Hand copies drift from BDS without anyone noticing.

**Fix — where each piece can come from, derived and verifiable**

The rule: BDS 1.26.63.1 (the install in `bds-reference/bds`) is the source; a captured BDS join is the **test oracle**, not the runtime input. The server builds every packet from a typed model, and a golden test checks that the encoded bytes equal the BDS capture.

| Data | Derive from | Verify against |
|---|---|---|
| Item palette + item component NBT | the 2225 ItemRegistry capture (`out/join/023_item_registry.bin`), parsed into the model; component NBT kept | byte equality of Zenith's encoded `ItemRegistry` with capture 023 |
| Creative content | the 2225 CreativeContent capture (`out/join/039`); group names cross-checked with `item_catalog` in the packs | byte equality with capture 039 |
| Recipes | already derived from the BDS packs with a wire oracle (`tools/bedrock-data recipes --verify`); keep, add it to the manifest | the existing CraftingData oracle |
| Block palette and states | classic block states exist only in the BDS executable (handoff 2026-11-12): re-run the Endstone export against 1.26.63.1; **compute** the FNV-1a network hash instead of trusting the stored one (as Falcon `BlockStateHasher.cpp` and Dragonfly `server/world/network_block_hash.go` do) | every computed hash equals the stored one; block hashes used in a 1.26.63.1 LevelChunk capture are all known |
| Biome definitions | relabel as 2225 now (it is identical); later parse into a model as Falcon does (`BiomeChunkGenDataRegistry.cpp`) so world generation and the wire use one source | byte equality with capture 033 |
| Jigsaw structure data | test first whether the client accepts the empty compound Falcon sends; if not, build it from `worldgen/` in `vanilla_1.26.50`+ packs, or parse the 2225 capture into a model | client join in Cinnabar; byte equality with capture 007 |
| Entity identifiers and entity properties | `entities.brarchive` in the BDS packs (plain JSON: identifiers, properties); Falcon derives properties from entity definitions (`EntityDefinitions.cpp:150-225`) | byte equality with captures 034 and 010–022 |
| Voxel shapes | `shapes.brarchive` (218 entries in a compiled `MCB` binary form, not yet decoded) → decode, model, encode; Falcon computes the packet from box data (`VoxelShapeRegistry.cpp:46-150`). Zenith's collision should then read the same shapes | byte equality with capture 008 |
| Camera presets, aim assist presets, camera spline, player fog | `cameras/` and `aim_assist/` folders in the packs; fog and spline are empty in a stock join | captures 035–038 |
| Trim data | patterns and materials from the item/recipe data in the packs (Falcon keeps a hand table, `ArmorTrims.cpp`) | capture 040 |
| Game rules, world clocks | code defaults with BDS names (Falcon builds both in code), checked against the capture | captures 006/025/030 |
| Loot tables, spawn rules, mob stats, biome tags/climate | read the BDS packs directly (`loot_tables`, `spawn_rules`, `entities`, `biomes`) with the existing `BdsPack` reader instead of hand copies | generator output equals the committed file |
| Effects and potions | no pack source: Endstone query or the protocol docs' enums; record that as their provenance | — |
| Block hardness, blast resistance, harvest tool/tier, item tool/armor/food stats | for data-driven items, `items.brarchive`; for classic natives, an Endstone query of BDS (the same route the block palette uses) | spot checks against BDS behaviour; tests per family |

**The tooling change:** one `bedrock-data refresh <bds-root> <capture-dir>` runs every generator and writes **one** manifest that lists every file in `src/zenith/data/` with its sha256, game version, protocol and source (BDS pack path, capture file, Endstone query, or `hand-authored` with a reason). A test fails if an embedded data file has no manifest entry. `ServerResources.Load` checks the manifest at boot and refuses to start if a file's protocol differs from `ServerIdentity.ProtocolVersion`. The block-definition generator moves out of the test project into `tools/bedrock-data`.

**What Falcon actually gives us here (and what it does not).** Falcon has no captured blobs at runtime: every join packet is built from typed structs and encoded once per protocol, then cached as bytes (`sendSharedLoginPacket`, `LoginHandler.cpp:170-180`). That is the model to follow. But Falcon's data itself comes from a **separate repository**, `Falcon-MC/BedrockData`, fetched by CMake at `GIT_TAG main` with no commit pin (`CMakeLists.txt:96-104`). It is not in this workspace, its generator is not visible, and its licence was not checked. The rest of Falcon's data is hand-written C++ tables (`ItemDataTable.cpp`, `BlockData.cpp`, `VanillaActorTable.cpp`, `ArmorTrims.cpp`) and a block-material table once generated from values read out of the Windows client with IDA (commit `79b63655`). So Falcon is a reference for **how to model and send** the data, not a data source. BDS stays the authority, as `HANDOFF.md` already says. PocketMine and Dragonfly also ship pre-dumped files (`pocketmine/bedrock-data` via composer; Dragonfly embeds `block_states.nbt`, `crafting_data.nbt`, `creative_items.nbt` and others), parsed into models.

---

## S4 — HIGH: hand-written vanilla tables have real gaps, with silent fallbacks

**Evidence**
- **Tools.** `World/Tools.cs:106-123` registers 18 items: no golden or netherite pickaxe, axe or shovel, no sword, no shears. `ToolTier` stops at `Diamond` (`:15-22`), so `golden_hoe` is registered as `Wood` and `netherite_hoe` as `Diamond`. Consequence in play: `ShouldDropBrokenBlock` (`Gameplay/WorldInteraction/BlockEditSystem.cs:709-719`) uses `Tools.AsTool`, which returns `ToolInfo.None` for an unregistered item, and `BreakDuration.IsHarvestable` (`World/BreakDuration.cs:45-50`) then fails. **Mining stone or diamond ore with a netherite or golden pickaxe drops nothing and digs at bare-hand speed.** `CuratedNames` (`Tools.cs:58-78`) is a second copy of the same list.
- **Three sources for dig data:** `DigProfiles.cs:89-145` (curated, keyed by one runtime id, so non-default states fall through), `SolidBuildingBlocks.cs` (another hand hardness table) and the catalog profiles derived from `block_properties.json`. `DigProfiles.TryGet` takes a lock on every call.
- **Hard-coded block sets:** `GravityIds = {Sand, Gravel}` (no red sand, concrete powder, anvil), `PassableIds`, 21-entry `PlaceableIds` (`World/Blocks.cs:186-188`), and exact-runtime-id checks `IsIce`, `IsPowderSnow`, `IsCraftingTable`.
- **Items:** `ArmorItems.cs` (25 rows, no turtle helmet, elytra, carved pumpkin); `ItemTags.cs:17-31` guesses tag membership from name suffixes (`n.EndsWith("_wood")`); `FoodItems.cs`, `BlockExperience.cs` are hand tables; tipped-arrow recipes are built in code with `aux = potion.Id + 1` (`RecipeRegistry.cs:159-197`).
- **Silent fallbacks to the embedded palette.** `Tools.cs:89`, `ItemStackLimits.cs:30` and `BlockLoot.cs:24` all do `_table ??= Build(ItemPaletteLoader.FromEmbeddedResource())`; `CreativeCatalog.CreateDefault()` does the same (`CreativeCatalog.cs:68`) and calls `Tools.Load` as a side effect. `Player.Durability` parses `item_durability.json` lazily, once per player (`Player/Player.cs:58-61`). If composition forgets a `Load`, or a test passes another palette, these index the wrong items and nothing fails.

**Why it hurts:** every new item family means editing C#, and the gaps are invisible until a player notices. The repo already has the right pattern for two tables (`item_stack_sizes.json`, `item_durability.json` are generated).

**Fix:** generate tool kind and tier, armor slot and points, food values, item tags, hardness, harvest tool/tier and gravity from data (S3's table says where each comes from). Collapse `DigProfiles` and `SolidBuildingBlocks` into the block catalog. Delete every `FromEmbeddedResource()` fallback inside a lookup: a table that is not loaded throws. Move `ItemDurability` off `Player`.

**References:** Falcon attaches behaviour by identifier through class registries (`FALCON_REGISTER_BLOCK` / `FALCON_REGISTER_ITEM` with a `matches()` predicate; its `AGENTS.md` states the rule "classes, not string checks"), but its numeric properties are still hand tables (`ItemDataTable.cpp`, `BlockData.cpp`). Dragonfly keeps tool tiers as typed Go values per item type (including gold and netherite). Neither is a reason to keep partial tables here.

---

## S5 — HIGH: tests and benchmarks build a different server than production

**Evidence**
- `zenith.Tests/IntentTestFixture.cs:72-83` constructs `ServerContext` with `RecipeRegistry.CreateDefault()`, `ItemDurability.CreateDefault(...)`, `CreativeCatalog.CreateDefault()` and no `ServerResources.Load` or `GameplayComposition`. It wires no event subscriptions; production subscribes `PlayerQuitEvent` → chunk residency release inline in `Server/ZenithServer.cs:168-174`.
- `ServerContext` still builds things when callers pass nothing: `BlockRegistry` (never read anywhere), `BucketItems` (a second one, next to `WorldModule`'s), a `Brewing ??` fallback, a `Diagnostics ??` fallback, `ServerAuthority ??=` and the whole `CommandRuntime` (`Server/ServerContext.cs:70-88`). Plan 006 step 1 records this as a deliberate deviation.
- `zenith.Benchmarks/RuntimeLoadHarness.cs:662,664` builds `new InventorySystem(players, world, context.Recipes, context.Creative)` without container policies, unlike production, so the benchmarks measure a different inventory system.
- `Player` requires a concrete `NetworkSession` (`Player/Player.cs:39`), so tests build a real `RakNetSession` plus a `RecordingRakNetServer : RakNetServer` that opens a real `UdpClient` per fixture; `RakNetServer` is not disposable, so those sockets leak during the test run.
- Coverage is thin exactly where the bugs are: no test file names `ContainerSessions`, `StackRequestApplier` (454 lines) or `InventorySlotResolver`; there is no test of two viewers on one chest, of breaking a chest while another player has it open, or of conservation across chest + floor + player for a cross-player request.

**Why it hurts:** bugs that depend on policies, authority or event wiring cannot appear in the main harness, which is one reason why "tests pass" has not meant "containers work".

**Fix:** one composition function that the server, `IntentTestFixture` and the benchmark harness all call, with a test entry point (in-memory storage, fake transport). `ServerContext` becomes a projection that constructs nothing. The quit → residency listener moves out of the `ZenithServer` constructor into the module that owns residency. `Player` takes only its client channel; profile and skin become a value the session owns. Tests stop opening sockets. Then add the missing container tests on that harness.

---

## S6 — HIGH: leaks and races at the session boundary

**Evidence**
- **Chunk residency leaks when a join is aborted.** `StartPendingPreSpawn` acquires residency for the whole view square up front (`Session/ChunkStreamSystem.cs:171-173`). Columns enter the player's known set only as they are published (`Player/PlayerChunkTracker.cs:223-238`, no acquire). The quit listener releases only the known set (`ZenithServer.cs:168-174`). The abort paths (`ChunkStreamSystem.cs:219-225` session closed, `:297-302` load error, `:360-365` player gone) cancel without releasing the rest. Columns acquired but never published keep a viewer forever and are never evicted: memory grows with reconnect churn.
- **RakNet close is not atomic.** `RakNetSession.Close` checks and sets a plain `bool` (`src/raknet/RakNetSession.cs:148-155`) and is reached from the tick thread (timeout), the receive thread (client disconnect) and game-loop sends. Under a race `OnSessionClose` and `RemoveSession` run twice, though the comment above says once.
- **A game callback runs under the session lock.** `SendFrameLocked` (`RakNetSession.cs:273-286`) calls `Disconnect(OutputBacklogExceeded)` while holding `_sessionLock`, which calls `Server.SessionListener.OnSessionClose`, which is game-layer code. `AGENTS.md` forbids holding a lock across an external callback; ADR §134 covers only the UDP send. If the cleanup sends to another session, two sessions can deadlock on lock order.
- **No exception boundary for inbound packets.** `NetworkSession.HandleDataPacket` (`NetworkSession.cs:457-481`) and `GameSessionHost.Receive` have no try/catch; a malformed packet becomes a transport-level "Error receiving datagram" with no session context, and the rest of the batch is dropped while the session stays up. Each handler has its own catch set (`InGameSessionHandler.TryDecode` is private to one handler and its comment admits the drift).

**Fix:** the pre-spawn publication owns its acquisitions and releases `square − known` on every terminal path (or acquires per column when it is remembered, as the post-spawn path does). `Interlocked.Exchange` for the close flag, and run the close listener after the lock is released. One try/catch in `HandleDataPacket` that logs packet id, handler and player and disconnects with a message; delete the per-handler catches.

---

## S7 — HIGH: `World.GetBlock` hides blocking I/O and terrain generation

**Evidence:** `World.ColumnAt` (`World/World.cs:273-281`) runs `_storage.GetColumnAsync(coord).AsTask().GetAwaiter().GetResult()` and builds the column when it is not resident. `GetBlock`, `TrySetBlock`, `GetBlockEntity` and `MarkBlockEntityDirty` all go through it, so any neighbour probe on the tick can stall the loop on disk or generation, and the session-thread readers of S1 can load columns concurrently with the tick. `SyncLoadCount` shows the problem is known, but the API still reads like a pure read.

**Fix:** gameplay uses a resident-only `TryGetBlock` by default; loading is an explicit, named operation that is forbidden on the game loop (debug assertion).

---

## S8 — HIGH: the join sequence has no single description

**Evidence**
- About 30 sends on the network thread in `ResourcePacksSessionHandler.cs:46-99` (jigsaw, voxel shapes, StartGame, entity properties, item registry, clocks, creative, trim, crafting, commands, biomes, five more replays, HUD, abilities, rules), with the order explained only in comments.
- Then spawn position, inventory ×4, hotbar, teleport, spawn status and weather in `ChunkStreamSystem.cs:317-329`, and in `ApplySpawnReady` the **same four inventory sends again** (`:139-142`).
- Crafting data and creative content are rebuilt for every join (`Protocol/InventoryProtocol.cs:37-41`), although they are immutable after boot.
- Resource-pack statuses other than "have all packs" and "completed" are ignored (`ResourcePacksSessionHandler.cs:34-101`), so a client in another state hangs.

**Fix:** one `JoinSequence` description whose phases follow the BDS capture (`docs/bds-differential-join.md`, `bds-reference/out/join/index.json`), executed by one owner. Immutable join packets (item registry, creative, crafting, biomes, entity data, shapes, cameras) are encoded once at boot and sent as bytes, as Falcon does. Remove the duplicate sends. `ChunkStreamSystem` keeps only chunk streaming. A golden test compares Zenith's join order with the capture's.

---

## S9 — MEDIUM: item identity is a convention, not a type

**Evidence:** a block stack holds a block-state runtime id (`World/StackId.cs:14`), and callers must remember `Blocks.NormalizeMergeRuntimeId` (called by hand at 6 sites). Pickup merges by block name (`PlayerInventory.TryAddUpTo`, `:245-252`) while ISR transfers require exact equality (`InventorySlots.TryTransfer`, `:47`), so two stacks that pickup would merge can refuse to merge by click. "Empty" has three spellings (`default(StackId)`, `StackId.AirBlock` = `FromBlock(0)`, `FromBlock(Blocks.Air)`), and `IsAirBlock` treats runtime id 0 as air although it is a real palette entry (`StackId.cs:64-66`). `ItemUserData` sorts only top-level NBT keys (`World/ItemUserData.cs:75-98`), so equivalent enchanted items may not stack. `PlayerInventory(bool seedStarterHotbar = true)` puts gameplay policy (a starter kit) in the domain constructor.

**Fix:** one factory normalises a block state to its item form, and `StackId` refuses unnormalised ids. A single empty value. Canonical NBT ordering at every depth. Longer term, the identity is what the wire says: item type (item network id) plus an optional block state, as in Falcon (`ItemDefinitionRegistry`, internal id = current protocol network id) and Dragonfly.

---

## S10 — MEDIUM: packet modelling has two conventions and no tests for the hard packets

**Evidence:** only the simple packets use the `[GamePacket]` generator; every complex one is hand-written (StartGame, AddPlayer, PlayerList, PlayerAuthInput, ItemStackRequest, InventoryTransaction, CraftingData, LevelChunk). Many outbound packets have an empty `Decode` (so they cannot be round-trip tested), others throw `NotSupportedException`, and `DataPacket.Encode()` returns empty by default (`Packets/DataPacket.cs:36-39`). `ClientPorts` has 75 `Send*` methods (`Gameplay/Ports/ClientPorts.cs`), with wire knobs such as `byte flags` in the domain port, and every feature edits the port, its implementation and the recording fake.

**Fix:** separate clientbound (encode) from serverbound (decode) packet types so empty overrides disappear; move hand-written packets onto the generator where its features already allow; add encode → decode golden tests against the BDS join capture for StartGame, AddPlayer, PlayerList, ItemRegistry, CreativeContent and CraftingData. Split `ClientPorts` by feature with domain verbs only.

---

## S11 — MEDIUM: configuration, events and statics on the network path

- `ServerConfig.Validate` both normalises and throws and runs three times (loader, `Program.cs`, `ZenithServer`); the config object is mutable and shared across threads. Split schema / validator / loader and produce one immutable validated record.
- `EventBus.Publish` logs and continues on listener exceptions (`Event/EventBus.cs:47-54`) while the game loop fails fast, and it is published from both threads. `ProtocolNegotiateEvent` has no subscriber and is documented as a footgun. Make it loop-only, count failures, delete the dead event.
- `FranchiseTokenValidator` keeps a static `HttpClient` and key cache, with two refresh loops (`ZenithServer.cs` and `Network/NetherNet/FranchiseTokenVerifier.cs`), and the transport boundary references `Zenith.Session`. One key service instance, passed to both.

---

## S12 — MEDIUM: docs contradict each other and the code

- `ARCHITECTURE.md` says the ECS covers "10 of 12 species"; `docs/roadmap.md` says "six of those twelve"; ADR §149 says every species moved; plan 006 counts 11 species systems.
- `docs/decisions.md` lists "Full creative catalog" as a non-goal, while the full catalog shipped (ADR §156).
- `ARCHITECTURE.md` still says `/` commands are out of scope; a command runtime exists.
- `AGENTS.md` says "commit + push the same day", while the user's rule is "never push unless asked" (plan 006 step 0 already flags this as open).
- There are two architecture documents (`ARCHITECTURE.md` in Portuguese, `docs/architecture.md` in English), 182 ADRs and about 266 Markdown files (~18 000 lines) under `docs/`. A contributor cannot tell which statement is current.

**Fix:** one current architecture document in English; the roadmap points at the plans in `plans/` instead of the old phase letters; remove the stale non-goal; the push rule follows the user. History stays in ADRs and `docs/history/`.

---

## S13 — MEDIUM: build, CI and test hygiene

- CI is one Ubuntu job (`.github/workflows/ci.yml`) with `-m:1 -p:BuildInParallel=false`, no NuGet cache, no hang timeout and no Windows leg, although development happens on Windows and `RakNetServer.cs:110-133` has Windows-only socket code.
- Timing-dependent tests (`TickPacingTests` asserts a sub-1.5 ms median, `Task.Delay` used to prove absence, `SpinWait` up to 10 s, a `FreePort()` race in NetherNet tests) and no `[Trait]` anywhere, so slow or socket tests cannot be left out of the inner loop.
- 257 test files in one flat folder; helpers mixed with tests; tests read repository files and one test regenerates data into the source tree.
- Duplicated infrastructure: two token buckets (`raknet/Extension/IpRateLimiter.cs`, `zenith/Session/TokenBucketRateLimiter.cs`), a second logger abstraction in NetherNet, hand-written NBT in `tools/bedrock-data/BlockPaletteWriter.cs`, a hand wire encoder in `tools/cinnabar-terrain-probe`.
- The RakNet leaf still defaults to `ProtocolVersion = 2193` / `"1.26.52"` (`src/raknet/RakNetServer.cs:62-63`); game-version data does not belong in the transport.

**Fix:** Windows + Linux CI matrix with cache and `--blame-hang-timeout`; `[Trait("Category", "Integration" | "Timing")]` and a documented fast loop; test folders mirror `src/zenith`; generators move to `tools/`; one token bucket; remove the version defaults from RakNet.

---

## Plan 006: what it covers, what is wrong, what is missing

| Plan 006 step | Assessment |
|---|---|
| Step 0 (record plan 005) | Done. The push-rule contradiction it flags is still open (S12). |
| Step 1 (one composition root) | Committed in `b59590d`. It removed the duplicated policy sets and the settable services, which is real progress. **I disagree with part of its recorded deviation.** Keeping immutable vanilla tables process-wide is acceptable, but only if each one is loaded from the one palette at boot and a missing load fails. Today `Tools`, `ItemStackLimits`, `BlockLoot` and `CreativeCatalog.CreateDefault()` silently fall back to the embedded palette, `Player.Durability` loads a table per player, and the test fixture and benchmark harness do not use the composition (S4, S5). The step's own "the test fixtures both call it" is not met. |
| Step 2 (one pipeline for living things) | Not verified in this pass: the damage, effect and hazard code was not read in depth (see "What was not read"). The direction matches PocketMine and Dragonfly; I would schedule it after S1–S5. |
| Step 3 (block behaviours, containers, item use) | Right direction, but it undercounts: about 15 files name a container, not 4. It must also include the viewer fan-out, close on removal for chests **and** crafting tables, tick re-validation of every open, per-open window ids, stack ids on stored slots, take-only result slots, and the tick-only resync from S1 (S2). |
| Step 4 (level and dimension) | Fine as written. |
| Step 5 (species as data) | Fine as written; `collisionBox` in `mobs.json` should come from the BDS `entities` pack, not be typed by hand (S3). |

**Not in plan 006 at all:** S1 (thread ownership), S3 (data pipeline and versions), S4 (hand tables and their gameplay gaps), S5 beyond step 1, S6 (leaks and races), S7 (hidden I/O in `GetBlock`), S8 (join sequence), S9 (item identity), S10–S13.

---

## Execution order

Each phase opens with its ADR (`docs/adr/TEMPLATE.md`), keeps commits around 800 lines, ends with the full suite green, Benchmarks building, this document or the follow-up plan updated, and a local commit. "Done when" lists what has to be true. Nothing is pushed without the user asking.

1. **Thread ownership and session lifecycle (S1, S6, S7).** Done when: no handler calls `session.Protocol.Inventory` or reads `Player.Inventory`, `Player.Windows` or `World` (a grep test enforces it); rejections are resynced on the tick in request order; `InventoryNetIds` and `PlayerInventory` assert the loop thread in debug builds; `SetHandler`, `AnnounceLeave` and the skin relay run only on the loop; one inbound exception boundary disconnects with context; an aborted pre-spawn releases every acquired column (test: residency count returns to zero after an aborted join); `RakNetSession.Close` is atomic and the close listener runs outside the lock; gameplay reads only resident blocks.
2. **One harness for production, tests and benchmarks (S5).** Done when: the server, `IntentTestFixture` and `RuntimeLoadHarness` call the same composition function; `ServerContext` constructs nothing; `Player` takes only its client channel; tests open no sockets; new tests cover two viewers on one chest, breaking an open chest, and conservation across chest + floor + player.
3. **Data pipeline for protocol 2225 (S3).** Done when: `bedrock-data refresh` regenerates every file in `src/zenith/data/` from `bds-reference` and the capture; one manifest lists every file with source, version, protocol and sha256; the server refuses to boot on a protocol mismatch; item palette, creative items, block palette and jigsaw are 2225; no packet is replayed opaquely, and golden tests show Zenith's encoded ItemRegistry, CreativeContent, CraftingData, BiomeDefinitionList, entity identifiers and properties, voxel shapes, camera and trim packets equal the BDS capture. Voxel shapes need the `MCB` decoder first; if that cannot be completed, the shapes are parsed from the capture into a model (still typed and verified), and the reason is written down.
4. **Vanilla tables from data (S4).** Done when: tool kind/tier (including gold and netherite), armor, food, item tags, hardness, harvest tool/tier and gravity are read from generated data; `DigProfiles` and `SolidBuildingBlocks` are gone into the block catalog; no lookup falls back to the embedded palette; a test mines stone with every pickaxe tier and gets the drop.
5. **Containers and inventory (S2, S9; plan 006 step 3 expanded).** Done when: chest, double chest, crafting table and brewing stand implement one container contract; every viewer sees every change; breaking any container closes every viewer's window; every open is re-validated on the tick; window ids are allocated per open; stack ids live on stored slots and pipelined requests succeed; result slots are take-only; block stacks are normalised by construction and there is one empty value. Then the furnace is one implementation plus data. Validate in Cinnabar before calling it done (the user's approval is needed for a real join).
6. **Join sequence (S8).** Done when: one description of the join drives all sends; immutable packets are encoded once at boot; no duplicate sends; the join order matches the BDS capture in a test.
7. **Plan 006 steps 2, 4 and 5**, as written, with step 5's collision boxes taken from the BDS entities pack.
8. **Packet model, ports, config, events, docs and CI (S10–S13).**

Phases 1 and 2 come first because every later fix needs an honest harness and a clear owner for each piece of state. Phase 3 comes before 4 and 5 because the tables and containers should be built on the 2225 data, not on the 2193 data.

---

## Progress

**Phase 1 — done (ADR §183).** Commits `7716188` (arrival/departure on the loop, inbound exception boundary, atomic RakNet close, pre-spawn residency), then the inventory/use-item/dig commit and the resident-reads commit that follow it on `develop`. Every "done when" of phase 1 holds:
- No in-game handler touches the inventory protocol, the inventory, the world or peer fan-out (`SessionHandlerOwnershipTests`). Rejections are queued in the request FIFO and answered on the loop in order; held-stack claims, the legacy drop, use-item interpretation and dig timing are checked on the loop (`HeldActionSystem`, `UseItemResolver`, `StackRequestApplier`, `BlockDigSystem`).
- `InventoryNetIds` asserts the loop thread in debug builds while a real loop runs. `PlayerInventory` has no such assertion: its readers on the loop are many and its network-thread readers are gone, so the source test is the guard for it.
- `SetHandler` is an atomic swap with no hooks; `IsInGame`/`IsSpawning`, the leave announcement and the skin/emote relays run on the loop.
- One inbound exception boundary disconnects with context. An aborted pre-spawn releases every column it acquired. `RakNetSession.Close` is atomic and the close listener runs outside the lock.
- On the loop, a column that is not resident is never loaded or generated: it reads as the unknown edge (bedrock) and refuses writes (`WorldThread`, `ResidentOnlyLoopReadsTests`).
- Pulled forward from phase 5 because S7 needed it: opening a chest or a crafting table is re-checked on the tick (block and reach), so a client can no longer make the tick create chest storage on an arbitrary cell.

**Phase 2 — done (ADR §184).** Every "done when" of phase 2 holds:
- `ZenithServer`, `IntentTestFixture` and `RuntimeLoadHarness` all build their services with `ServerRuntime.Compose`. The server and `GameplayCompositionTests` register every system with `RegisterGameplay`; the load harness registers a measured subset on its own loop, each system constructed from the same services (the container policies, block policies, durability, events and movement allowance production uses).
- `ServerContext` constructs nothing (`RuntimeCompositionTests`); the unused `BlockRegistry` member is gone. The quit → residency listener and the presence announcer are subscribed by the builder, so tests run them.
- The domain `Player` holds only its client channel; the session layer reaches the network session through `player.Session` in `Zenith.Session`.
- `RakNetServer` opens its socket when it starts, so tests open no sockets.
- New tests cover two viewers on one chest, breaking an open chest, and conservation across chest, both players and the floor. The two bugs they exposed (only the actor was sent the chest's new content; breaking a chest left the other viewers' windows open) are fixed, as the brewing stand already behaved. Breaking a crafting table while another player uses it is still not handled; that is part of the container contract (phase 5).

`World/IBlockRegistry.cs` and `World/BlockRegistry.cs` (ADR §112's seam), no longer referenced after phase 2, were deleted in phase 3 with the user's approval.

**Phase 3 — done (ADR §185).** Commits `28f1168` (3a), `37b2c6a` (3b) and the phase 3c commit after them. Every "done when" of phase 3 holds:
- Saved stacks are identified by name (`SlotBlob` v6); v1–v5 saves migrate through the frozen 2193 id table, so a palette change no longer turns saved items into other items.
- The item palette and creative content are decoded from the BDS 1.26.63.1 capture; Zenith's ItemRegistry and CreativeContent equal the captured bodies byte for byte.
- The block families 2225 changed or added come from Dragonfly's state list and were confirmed against a local BDS; every network id is its state's hash.
- No join packet is replayed opaquely. Biomes, voxel shapes, camera and aim-assist presets, camera spline, player fog, trim data, entity identifiers, entity properties and jigsaw structures are typed models (or NBT trees) built from `data/join` and checked against the capture by hash. `join_static` keeps only the world clocks, default game rules and unlocked recipes, each decoded into a model at load.
- `data/manifest.json` lists every data file with its source and sha256 and is verified at boot.

Two of phase 3's "done when" items, settled after it:
- `bedrock-data refresh` exists since phase 4 (ADR §186): it regenerates every derived data file from `bds-reference` and the capture, and `--check` proves the committed files are what their sources produce.
- CraftingData is **not** byte-equal to the capture, by design. BDS also sends furnace, smithing, stonecutter and multi recipes, 44 tipped-arrow and 41 stack-NBT recipes Zenith cannot craft; sending them would show recipes the server refuses. What holds instead: the recipe data comes from the BDS behaviour packs and the `recipes --verify` oracle proves every aux-free grid recipe BDS sends has an equivalent (0 missing of 4045). Making the packet byte-equal means implementing those stations first; it is the user's call whether that is wanted.

Phase 3 did not cover, by design: the classic block palette is still the 1.26.52 Endstone export apart from the six replaced families (regenerating it needs the Endstone plugin).

**Phase 4 — done (ADR §186).** Every "done when" of phase 4 holds:
- Tool kind and tier (gold, copper and netherite included), stack sizes, durability, recipe tags, effective and harvest tools, minimum harvest tier and gravity are read from `vanilla_items.json` and `vanilla_blocks.json`, which a behaviour pack dumped from a stock BDS 1.26.63.1. Hardness, blast resistance and light come from minecraft-data 1.26.60 (`block_properties.json`, all 1480 block types; obsidian is 35, not the Java 50 the old table carried).
- `DigProfiles` and `SolidBuildingBlocks` are gone, and so is the name-guessing tool generator: every dig profile is derived. The 59 wrong "requires tool" flags, the 20 wrong tiers and the 99 missing effective tools the old rows had are corrected by construction, and the 159 block types new in 1.26 can be mined.
- No lookup falls back to the embedded data: tools, stack sizes, drops, durability and the block palette throw when not loaded (source test); `Player` no longer parses durability.
- A test mines stone with every pickaxe tier and gets cobblestone; another checks the server's harvest verdict against BDS loot for all 1480 blocks and 13 sampled tools.
- Food and armor values stay hand-authored (BDS does not report them for native items); BDS's tags now check their coverage, which added copper armor, the turtle helmet and the elytra.

Phase 4 did not cover: flammability of the 159 block types new in 1.26 (no available source has it; they read as not flammable); the drop model itself (`block_definitions.json` drops stay Zenith's rules; BDS loot only decides who gets them).

**Phase 5 — implemented (ADR §188); the real-client check in Cinnabar waits for the user's approval.** Commits `702ce2c` (5a), `91288da` (5b), `681fb93` (5c), `f00c07c` (5d) and the 5e commit after them. Every other "done when" of phase 5 holds:
- Chest (single and double), crafting table, brewing stand and the furnaces implement `IBlockContainer`. One open path and one close path serve them all, and `BlockContainers` is the one place that names container blocks.
- Every viewer is sent every change; breaking any container closes every viewer's window; every open is re-checked on the tick (block and reach); window ids are allocated per open, 1 to 99; the craft result and the furnace output are take-only.
- Stack network ids follow the stack and are checked strictly (positive = the slot's id, negative = the request that last changed the slot, 0 = empty), so two pipelined takes both succeed. They live per session, not on the stored slot; ADR §188 gives the reason.
- `StackId.FromBlock` normalises a block stack to its item form, and `StackId.Empty` is the only empty value.
- The furnace, blast furnace and smoker are one implementation plus data: recipes from the BDS packs (`bedrock-data furnace-recipes`, in `refresh --check`), fuel times from PocketMine's Bedrock table.

Then (5e): smelting pays its Bedrock experience when the output is taken or the furnace breaks; the campfire and soul campfire cook four foods from the pack recipes; and a blast spills containers and campfires the way a break does, closing their windows. Before, it left the windows open, the contents gone and the block entity orphaned.

Phase 5 did not cover: barrels, hoppers, shulkers and anvils (each is now one implementation of the contract), and campfire waterlogging, silk touch and flaming arrows (Zenith has no waterlogged blocks, enchantments or burning projectiles).

**Phase 7 — done (ADR §191, §192, §193): plan 006 steps 2, 4 and 5.**
- **Step 2:** one pipeline for living things. `Living` is a struct handle over a player or a mob, with one `EffectSystem`, one `HazardSystem` and the shared damage stages; mob damage returns its breakdown. Five systems are deleted.
- **Step 4:** the level is split from the dimension. `Level` holds the rules, difficulty and weather; `World` is one dimension that knows its level; `Player.World` is the dimension and `Player.Level` the level.
- **Step 5:** species as data. Collision boxes come from the BDS entities (the golem and cod sizes were wrong), there is one `RegisterSpecies` line per species, one actor spatial index serves every area query, and potions travel as data on the projectile.

**Phase 6 — done (ADR §190); the real-client check waits with phase 5's.** Every "done when" of phase 6 holds:
- `JoinSequence` is the one description of the join, and its stages follow the BDS capture. The world entry and the spawn release run on the loop, so the resource-pack handler no longer reads world state.
- The immutable packets are encoded once at boot (`JoinPackets`).
- Nothing is sent twice: the four inventory windows go once, before crafting data.
- `JoinSequenceGoldenTests` compares Zenith's join with the capture's 58 packets, in order and with counts. The differences are declared next to the description.
- "Refused" and "send packs" no longer leave a client waiting.

**Phase 8 (S10–S13), started with the user's go-ahead.** Split into steps, each with its own ADR and commit:
- **8a — done (ADR §194).** A packet declares what it models. `IEncodable` is what can be sent and `IDecodable` what can be read; `DataPacket` has neither. 27 pretend decoders (empty or throwing) and 5 pretend encoders are gone. Sending takes `IEncodable`, decoding requires `IDecodable`, and `PacketCapabilityTests` guard it. The wire is unchanged: the join golden tests pass untouched.
- **8b — golden tests done (ADR §195).** The BDS StartGame (73 KB) and PlayerList (293 KB) bodies decode with nothing left over and re-encode to the same bytes. StartGame models every field, including the 98 data-driven block definitions BDS sends and Zenith does not (finding: check with a real client). AddPlayer has no capture (one player). CraftingData cannot be byte-equal by design. Then six hand-written packets moved onto the generator: SetActorMotion, SetActorLink, NetworkChunkPublisherUpdate, ResourcePackStack, ResourcePacksInfo and LevelChunk. Their constant fields became typed fields and lists (packs, experiments, saved chunks, blob ids, the sub-chunk limit), and `GeneratedPacketWirePinTests` proves the bytes did not change. The rest need generator features it lacks (NBT, value transforms, unions, item-stack descriptors), as the 8a inventory lists.
- **8c — done (ADR §196).** The client ports take domain values: `bool onGround` for the movement flag byte, a `WindowKind` for the window-type byte (the three furnaces each have their own window), an `ArmSwing` for the swing-source string, and the `EffectType` for the effect id. The protocol maps each to exactly the wire value sent before (`ClientPortVocabularyTests`). Removing the window-type argument exposed 27 test calls that would have silently passed 255 as a generation; they were fixed.
- **8d (S11), config done (ADR §197).** The config and its sections are records with `init` properties. `Validated()` is the one pure normalize-and-validate step; the loader runs it once and `ZenithServer` only for a config built in code. Auth reads its modes from the data, so login no longer rewrites the shared config, and tests pass a config to the fixture instead of editing the live one. Then events and keys (ADR §198): `Publish` asserts the loop and no handler or transport publishes, listener failures are counted, and the dead `ProtocolNegotiateEvent` is gone. One `FranchiseKeyService` (one HTTP client, one cache, one refresh loop run by the server) feeds both the RakNet login and the NetherNet verifier.
- **8e (S12, S13).** CI, test categories and RakNet are done (ADR §199):
  - a Linux and Windows CI matrix with a NuGet cache, a 5-minute hang timeout and parallel builds;
  - `Integration` and `Timing` traits, with a documented fast loop;
  - no game version in RakNet.

  Then docs and duplication (ADR §200):
  - the root `ARCHITECTURE.md` is the one architecture document, in English and checked against the code;
  - the push rule, the creative-catalog non-goal and the roadmap's current position no longer contradict the code;
  - the palette tool encodes with `libs/nbt`.

  Three duplications stay on purpose: the two token buckets, NetherNet's logger (ADR §140) and the Cinnabar probe's own encoder. ADR §200 gives the reasons.

**Phase 8 — done (ADR §194–§200).**

**Foundations after phase 5 — done (ADR §189).** Asked for before phase 6. The base now expresses what phase 5 had to leave out:
- two block layers per cell (waterlogging), stored, saved and sent;
- typed enchantments, with names, levels and acceptance from BDS, wire ids checked against the creative capture, and silk touch read by loot;
- projectiles that carry fire, plus a block-hit hook;
- block contact effects as data, which gives the soul campfire its own damage;
- a machine port on containers for hoppers, through which a furnace keeps its experience.

The features built on these foundations (bucket waterlogging, flow around held water, flaming arrows lighting campfires, hoppers, barrels, shulkers, anvils) are each one implementation now.

The last item of phase 3 (S3, table row "Loot tables, spawn rules, mob stats, biome tags/climate") is done in ADR §187: `bedrock-data pack-tables` rewrites every pack-owned field of `mobs.json`, `loot_tables.json`, `spawns.json` and `biome_tags.json` from the BDS packs and keeps the fields the server decides; `refresh` runs it. It corrected the spider's damage (2), the skeleton's lightning immunity (it has none), the iron golem's and bat's fall immunity, the cod's health (3) and missing biome tags. The tables still marked hand-authored are `effects.json`, `potions.json`, `entity_rules.json` (no pack source) and `brewing_recipes.json` (normalized by hand from the pack).

Not covered by phase 1, by design: the login and resource-pack handlers still read world settings and send the catalogs while building the join (S8, phase 6); commands ran on the network thread and returned feedback (ADR §100); they run on the loop since ADR §205.

## What was read and what was not

**Read in full or in the relevant parts:** `HANDOFF.md`, `AGENTS.md`, `ARCHITECTURE.md`, plan 006 (before and after step 1), the headings and key sections of plan 005, `plans/README.md`, the catalog-completeness report, `docs/roadmap.md` (current position), `docs/decisions.md`, the ADR index; in code, everything cited above, re-read at `b59590d`. Subagents read the inventory, container, crafting and item/block identity code end to end, the Server, Session, Protocol, Packets, Network and Event layers and the packet generator, the RakNet/NetherNet/leaf libraries and tools at the level described in S6 and S13, a sample of about 15 test files plus repository-wide searches, and every file in `src/zenith/data/` with its loader and consumers. Every finding marked CRITICAL or HIGH was confirmed by reading the code myself.

**In Falcon:** the CMake data pipeline, the recipe table and craft validation, the item network-id table, the creative table, the block palette registry and block-state hasher, the join sequence in `LoginHandler.cpp`, and the registry patterns. Not read: the `Falcon-MC/BedrockData` repository (not present, not fetched), the packet encoders, the container managers, most tests.

**Not read, or only skimmed:** plans 001 to 004 and the dated reports other than the catalog one; most ADRs beyond titles; the damage, effect, hazard and species systems (so plan 006 step 2's evidence was not re-checked); movement, gravity, fluids, projectiles, minecarts; command runtime, permissions, filters; terrain generation and `FastNoiseLite`; LevelDB and NBT internals and the persistence codecs; most of NetherNet (WebRTC, signalling); the login identity and skin parsers; most packet bodies; most of the ~1 900 tests; `.cursor/rules` and `.claude/skills` contents. None of these areas is claimed to be free of problems.

**Not done:** no build, no test run (another session was building in the same folder), no run of Zenith, no real client join, no run of Falcon.
