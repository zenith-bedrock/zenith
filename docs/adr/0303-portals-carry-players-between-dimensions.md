# ADR §303 — Portals carry players between dimensions through ChangeDimension

> Part of the [decision log](README.md). Code and docs cite this record as `ADR §303`. After ADR §301 (a world per dimension) and §302 (their terrain).

**Context:** With three dimensions (ADR §301, §302) a player still had no way between them, and nothing on the wire could say which dimension a client is in:
- StartGame always said the overworld, and there was no ChangeDimension packet.
- A player saved in the Nether (player data v4, ADR §300) would have joined the overworld at its saved coordinates.
- Obsidian frames did nothing when lit; portal blocks had no rule.

How it is done elsewhere:
- **The wire.** ChangeDimension (0x3d) is, in the Mojang schema and Falcon's 2225 codec, a varint dimension, a float position, a respawn flag and an optional uint32 loading-screen id. Falcon sends the destination feet position and no loading screen. The client drops its terrain and actors, shows the loading screen until it has chunks, then sends PlayerAction `DimensionChangeSuccess` (14; Falcon also takes action 13 while it waits). Falcon then teleports the player where it stands and sends it the actors of the new dimension.
- **Nether portals** (Falcon's `ObsidianBlock::tryLightPortal`, `PortalBlock`): fire lit on or above obsidian looks for a frame along x, then z, at most 23 wide, the inside 2..21 wide and 3..21 high, every side obsidian; the inside becomes `minecraft:portal` with `portal_axis` x or z. A portal block needs portal or obsidian above, below and on both sides along its axis. A player standing in one for 80 ticks (Creative: 1) crosses; the destination column is the source divided (into the Nether, truncating) or multiplied by 8. There the nearest portal within 128 blocks in resident columns is used, nearest horizontally, then in height; else a 4×5 frame with a 2×3 portal is built on the highest ground with five cells of air (never lava, never the Nether's bedrock, never water in the overworld; into the Nether no higher than y 115). A crossing starts a cooldown of 300 ticks.
- **End portals** (Falcon's `EndPortalBlock`): stepping in from the overworld carries the player to the End at (100, 50, 0) on a 5×5 obsidian platform at y 49 with four cells of air above it, rebuilt each time; from the End, to the world spawn.

**Choice:**
- **`ChangeDimensionPacket`** (generated, encode and decode) as above. `IWorldChannel.SendChangeDimension(dimension, x, y, z, respawn)`. StartGame carries the player's dimension, and its spawn position stays the overworld's world spawn.
- **`DimensionTravel`** moves a player, on the loop:
  - **Begin:** the old dimension's players are told to remove the traveller; its chunks there are forgotten and their residency released (`PlayerChunkTracker.ForgetAll`, which also drops in-flight streams); the player is placed in the destination (`Player.MoveToDimension`, which resets the fall peak); its movement input is ignored (`BeginTeleport`) and it is marked as changing dimension; ChangeDimension is sent with the feet position. The destination's chunk stream sends the terrain, because the player is now one of its players (ADR §301).
  - **Complete:** on PlayerAction 14 (or 13 while waiting, as Falcon), recorded as an intent and applied on the loop: the player is teleported where it stands and paired with the destination's players (each gets the other's actor).
- **`NetherPortals`** ports the frame check, the portal's survival rule, the scaled target, the nearest-portal search over resident columns, the landing and the built frame. Flint and steel lights a frame instead of a fire when the clicked-beside cell is inside one (not in the End).
- **The nether portal block is a block kind.** `minecraft:portal` is `NetherPortal` in `block_definitions.json` (no drop). Its shape says when it can stand, so breaking a frame takes its portal down through the existing block updates. The end portal block keeps no such rule: the game's exit portal stands in a bedrock rim, which Falcon's end-portal rule (frame or portal on four sides) would break at the first neighbour update.
- **`PortalSystem`** runs once per tick for every player, before the chunk stream:
  - applies the change-done intent;
  - counts a player's ticks in a nether portal (80, Creative 1), steps it into an end portal at once, and honours the 300-tick cooldown;
  - asks the environment policies for every cell a crossing builds (the frame, the End's platform) under a new cause, `EnvironmentCause.Portal`, before writing any; one refusal drops the crossing, nothing is written and the cooldown starts (plan 002's rule: no environment writer is unpoliced);
  - loads the destination's 3×3 columns around the landing **off the loop**, holding them resident, and finishes the crossing on the first tick they are all there. The tick never waits on generation (ADR §183); Falcon generates the destination chunk synchronously, which Zenith's loop does not allow.
- **A player saved in the Nether or the End joins there** (player data v4): login places it in that dimension before it is admitted, and the spawn heal uses that dimension's terrain.
- **Dying outside the overworld respawns in the overworld** at the world spawn, through ChangeDimension with `respawn` set, as there are no beds or anchors yet.

**Why:** ChangeDimension is the only way the client changes dimension; without it, the Nether is unreachable. Following Falcon's order (remove, move, change, stream, then pin and pair on the client's word) keeps the client from seeing the old dimension's actors or a position it has not loaded. Porting the frame and destination rules keeps portals linking as players expect: build a portal in the overworld, find its partner at an eighth of the coordinates.

**Invariants:**
- `PortalTests`:
  - ChangeDimension's bytes are the id, the zigzag dimension, three little-endian floats, the respawn flag and an absent loading-screen id, and they decode back;
  - a fire inside a 4×5 frame fills the 2×3 inside with portal along x; an open frame lights nothing; nothing lights in the End;
  - a portal block stands while its frame does and not after a side is removed;
  - the crossing scales by 8 and truncates toward zero;
  - a Creative player in a portal crosses to the Nether once the destination columns are loaded, not before; the client is sent ChangeDimension(Nether, feet, no respawn); the player stands in a portal built there; after the client's DimensionChangeSuccess it is teleported once and no longer waiting;
  - a player stepping into an end portal arrives on the End's platform, which is obsidian under air;
  - a survival player crosses after 80 ticks, not 79;
  - a destination the environment policies refuse is not built and the player stays.
- `WorldWriterInventoryTests`: `PortalSystem.Write` is a policed environment writer.
- `GameplayCompositionTests` lists `PortalSystem` before the chunk stream.
- `ArchitectureBoundaryTests`: a dimension change writes the player's position (owner `Player.MoveToDimension`).

**Non-goals:**
- **End portal frames filled with eyes of ender**, strongholds and their portal rooms, **end gateways** and the gateway teleport. Zenith's terrain has no strongholds, so a survival player cannot reach an end portal yet; the End can be reached through an end portal block placed by other means (none in survival). The frame-filling interaction is in the terrain plan's remaining list with strongholds.
- **The dragon fight and its exit portal activation** (the exit portal is lit from the start, ADR §302).
- **Actors crossing:** mobs, items and projectiles do not use portals (actors stay in the overworld, ADR §301).
- **Portal search beyond resident columns.** BDS tracks portals in its portal record (`portals` key) and finds one 128 blocks away even when its chunk is not loaded; Zenith, like Falcon, finds only portals in resident columns and otherwise builds a new one. Persisting portal positions is in the plan's remaining list.
- **Protect regions name no dimension.** A region guards the same coordinates in every dimension, now that there are three; a region needs a dimension field and the module's commands a way to name it. In the plan's remaining list.
- **The portal's nausea overlay and sounds** (client-side or `LevelSoundEvent`s not sent yet), and the loading-screen id.
- **Checked against a real client.** The packet follows the schema and Falcon, but no BDS capture of a dimension change exists in `bds-reference` to golden-test against, and Zenith's agents never run a client. The test plan for a human: light a portal, stand in it, check the Nether loads and the player stands in a portal; walk back; die in the Nether and check the respawn lands at the world spawn.

**Deferred:** None.

**Verification:** `build/check.sh --full`.

**Status (December 2026):** Shipped. `Packets/ChangeDimensionPacket.cs`, `Protocol/WorldProtocol.cs`, `Gameplay/Ports/ClientPorts.cs`, `Gameplay/WorldInteraction/Portals/{DimensionTravel,NetherPortals,PortalSystem}.cs`, `World/{Blocks,BlockCatalog,BlockShapes,KnownBlock,States/StateKeys,Shapes/PortalShapes}.cs`, `data/{block_definitions,manifest}.json`, `Player/{Player,PlayerIntents,PlayerChunkTracker}.cs`, `Session/{JoinSequence,Handler/LoginSessionHandler,Handler/InGameAuthInputHandler}.cs`, `Gameplay/WorldInteraction/Fluids/BucketSystem.cs`, `Gameplay/Survival/MovementSystem.cs`, `Gameplay/Policy/EnvironmentChangePolicy.cs`, `plans/002-environment-change-policy.md`, `zenith.Tests/{PortalTests,WorldWriterInventoryTests,GameplayCompositionTests,ArchitectureBoundaryTests}.cs`.
