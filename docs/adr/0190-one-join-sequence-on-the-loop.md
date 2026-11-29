# ADR §190 — Describe the join once, run it on the loop, and send the immutable packets as bytes encoded at boot

> Part of the [decision log](README.md). Code and docs cite this record as `ADR §190`. Phase 6 of `plans/codebase-diagnosis-2026-11-28.md` (S8).

**Context:** Measured at `1cfda86` (diagnosis S8):
- **Sends are scattered over five places, and the order lives only in comments:**
  - the login handler;
  - the resource-pack handler: about 35 sends on the network thread, reading the clock, the world rules, the difficulty and the player;
  - `ChunkStreamSystem`'s spawn release;
  - `ChunkStreamSystem`'s client-initialized step, which sends the four inventory windows a second time;
  - `ChunkRadiusNegotiation`.
- **The immutable catalogs are rebuilt for every join:** item registry, creative content, crafting data and unlocked recipes. The join data (jigsaw, voxel shapes, entity properties, biomes, entity identifiers, fog, cameras, trims) is re-encoded each time too.
- **The order drifted from BDS** (`bds-reference/out/join/index.json`, 58 packets):
  - Inventory and hotbar come after the chunks instead of before crafting.
  - Abilities and game rules come after the cameras instead of before the biomes.
  - Health comes at world entry, and unlocked recipes before the spawn signal.
- **Resource packs:**
  - "Refused" is ignored, and a "send packs" request is ignored, so the client waits forever.
  - `resource_packs_info` says the packs must be accepted, where BDS says they need not be.

**Choice:**
- **`JoinSequence` is the one description of what a joining client is sent, in BDS's order, stage by stage:**
  - **Login accepted:** play status, then resource-pack info.
  - **Pack stack:** sent on "have all packs", or on "refused", since Zenith has no packs to refuse.
  - **World entry:** world clocks, jigsaw, voxel shapes, start game, entity properties, item registry, spawn position, clock registry, difficulty, commands enabled, adventure settings, abilities, game rules, Zenith's local actor data and attributes, biomes, entity identifiers, fog, cameras, creative content, trims, the four inventory windows, hotbar, crafting data, commands.
  - **Spawn release** (central chunks delivered): health, the spawn signal, unlocked recipes, then Zenith's teleport and weather.
  - **Client ready:** the player enters the world; nothing is re-sent.
  - The network settings stay where the client asks for them, and the chunk radius answer where the client requests it.
- **The world entry and the spawn release run on the loop.**
  - The resource-pack handler only records that the client completed; `JoinSystem` runs the world entry on the next tick and switches the handler.
  - `ChunkStreamSystem` keeps the streaming and the readiness barrier. It calls the spawn release; the client-ready step moves to `JoinSystem`.
- **What is immutable after boot is encoded once.** `JoinPackets` holds each one as bytes (`EncodedPacket`), built by `ServerResources`: item registry, creative content, crafting data, unlocked recipes, biome definitions, entity identifiers and properties, voxel shapes, jigsaw, trims, fog, the three camera packets. A join sends those bytes.
- **Resource packs follow BDS:**
  - `must_accept` is false, and the world template version is `0.0.0`.
  - "Refused" proceeds.
  - "Send packs" names packs this server does not have, so the client is told so and disconnected.
- **Left out on purpose, or added on purpose, as data next to the description** (the golden test reads both lists):
  - Not sent, unlike BDS: the encryption handshake, the sleep-state level event, the player's own player-list entry, the structure feature, and the respawn packets.
  - Sent, unlike BDS: local actor data, attributes, the teleport, the weather, and the chunk publisher and chunks.

**Why:**
- Falcon builds the join packets once at boot and sends bytes. PocketMine and Dragonfly also send their immutable catalogs from a cache.
- A single description is what lets a test compare the order with BDS's.
- Running the world entry on the loop removes the last world reads from the network thread that phase 1 left (S1, S8).

**Invariants:** `JoinSequenceGoldenTests`: a golden test runs a real join through the session host. It checks that the packets Zenith sends, without the declared additions, are BDS's captured sequence without the declared omissions, in order, with the same counts. No packet is sent twice. The cached bytes equal a fresh encoding. Resource-pack responses: "refused" proceeds, "send packs" disconnects with a message, and the stack is sent once.

**Non-goals:** Encryption and the sleep and structure features.

**Deferred:** None.

**Verification:** Full suite and Benchmarks build. New tests: `JoinSequenceGoldenTests` (order and counts against the capture, the declared lists, the cached bytes) and three `ResourcePacksSessionHandlerTests` (refused, send packs, completed twice). Changed tests: join helpers tick `JoinSystem` for the world entry and the client-ready step, and the spawn-ready tests moved from `ChunkStreamSystem` to `JoinSystem`. No real-client run; this is the phase whose changes a real client is likeliest to notice (inventory before chunks, no resend after spawn).

**Status (November 2026):** Shipped, pending the real-client check. `Session/{JoinSequence,ChunkStreamSystem}.cs`, `Session/Handler/{LoginSessionHandler,ResourcePacksSessionHandler}.cs`, `Protocol/{JoinPackets,InventoryProtocol}.cs`, `Packets/{EncodedPacket,ProtocolInfo}.cs`, `Player/PlayerIntents.cs`, `Server/{ServerContext,Composition/ServerResources,Composition/WorldModule}.cs`.
