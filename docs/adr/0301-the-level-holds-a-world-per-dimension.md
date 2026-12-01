# ADR §301 — The level holds a world per dimension, each with its own height, and the world's systems run per dimension

> Part of the [decision log](README.md). Code and docs cite this record as `ADR §301`. Step 2 of the world work after 9f (ADR §300): the Nether and the End as dimensions. This record is the plumbing; the generators are ADR §302 and travel ADR §303.

**Context:** ADR §192 split the level from the dimension, but only one dimension existed:
- `Level` held one `World`, `Overworld`, and refused a second.
- `WorldColumn` was 24 sections from y −64, as constants (`WorldColumn.MinY`, `MaxY`, `SectionCount`, `InRange`). Gameplay read them directly (block edits, gravity, random ticks, the snow melt, lightning, natural spawns, light).
- Every world system was built with the one `World` (`ServerServices.World`) and ticked with every online player: a player in another dimension would have had its digs, placements, buckets and chunk stream run against the overworld.
- Mobs, projectiles and the other actors live in one ECS, built for the overworld, and every species system sends to and targets every online player.

BDS builds each dimension with its own height (Dragonfly's `Range()`, Falcon's `getMinY`/`getMaxY`): the overworld −64..319, the Nether 0..127, the End 0..255. The client reads a LevelChunk's sub-chunks and its biome sections for exactly that range: a Nether column carries 8 biome sections, not 24.

**Choice:**
- **`DimensionHeight`** is a dimension's range in whole sections: `Overworld` (−64, 24), `Nether` (0, 8), `End` (0, 16), with `Contains`, `MaxY`, `SectionIndexOf` and the wire's lowest sub-chunk index. `DimensionHeight.Of(dimensionId)` maps BDS's ids.
- **A `Dimension` has its height**, and `Dimension.CreateNether`/`CreateEnd` build the other two.
- **`WorldColumn` takes its height from its dimension id.** Its arrays, `Get`, `Set`, the block-entity key and the wire use it: the LevelChunk body writes sub-chunk indices from the dimension's lowest one and one biome section per section of the range. `WorldColumn.InRange` and the other statics are gone; the column codec stores y offsets from the column's own floor and rejects a section index outside its range.
- **`World` is one dimension, given at construction** (`dimension:`; the overworld by default, so every existing caller is unchanged). It reads and writes its columns under its dimension's keys (ADR §300) and exposes `Height`. Its gameplay checks (`GetBlock`, `TrySetBlock`, block entities) use that height.
- **`Level` holds a world per dimension id**: `Overworld`, `Nether`, `End` (null until made), `Dimension(id)` and `Dimensions`. `Adopt` refuses a second world for the same id. What a player keeps (`PlayerPersistence`) is the level's: every dimension of a level shares the overworld's, so a player is saved once, with its dimension (ADR §300).
- **Gameplay asks the world it acts on for its height** (`world.Height`): block edits, gravity's fall scan, random ticks, the snow melt's sky scan, lightning, natural spawns and light. Code that is only ever overworld generation (`ChunkPayloads`) names `DimensionHeight.Overworld`.
- **The world module registers each world system once per dimension**, in place of once. `ServerServices.RegisterPerDimension(world => new XSystem(world, ...))` registers, for each dimension of the level, a `DimensionScopedSystem` that ticks the inner system with only the online players whose world is that dimension. The instances of one system are registered together, so the module's order holds within every dimension and the systems around them keep their place. The instances of a system share its timing metric: the diagnostics layout has one per system class.
  - Per dimension: block dig and edit, buckets, item use, gravity, block updates, random ticks, floor drops, experience orbs, containers and inventory, brewing stands, furnaces, campfires, chunk streaming and residency.
  - Once, for every player: world-state sync, weather (the level's), hunger, effects, equipment, join and presence.
  - Inside a system nothing changes: it already acts on the world it was built with and on the players it is ticked with. A block change fans out to that list, so a player in another dimension is never sent it.
- **Actors stay in the overworld.** The entity module's systems are registered scoped to the overworld (`ServerServices.ScopeTo(level.Overworld)` while it registers), so a mob only sees, targets, hurts and is replicated to players in the overworld. The hazard system is the exception (`RegisterUnscoped`): it judges players in every dimension, each against its own world, and mobs against the overworld.
- **Players see only the players of their own dimension**: `PlayerVisibility.AnnounceJoin` and `RefreshPeerView` pair only players with the same world. The player list (the tab list) still shows everyone, as BDS's.

**Why:**
- The height must follow the dimension, or the client misreads every Nether and End chunk (biome sections past the range are read as the border blocks and block entities that follow).
- Running a system per dimension, with the players of that dimension, keeps each system's code unchanged and gives every fan-out the right audience for free. The alternative — every system resolving `player.World` and filtering its own peers — touches dozens of methods in inventory, items and blocks, and one forgotten fan-out leaks a block change into another dimension.
- Keeping actors in the overworld, explicitly scoped, is the honest limit of this step: mobs, projectiles and dropped-item physics are written against one world, and their ECS has no dimension. Moving them is its own work (see Non-goals).

**Invariants:**
- `DimensionPlumbingTests`:
  - the three heights are BDS's, and a column's arrays, `Get`/`Set` and `Contains` follow its dimension;
  - a Nether column's LevelChunk has sub-chunk indices from 0 and exactly 8 biome sections; an End column 16;
  - a column with an entity and a fall round-trips through the codec in the Nether and in the End;
  - a level adopts one world per dimension and refuses a second; the Nether's and the overworld's columns at one (x, z) are stored apart and do not see each other; every dimension shares the overworld's player persistence;
  - a scoped system is ticked with only the players of its dimension, and the composition registers the per-dimension systems for each dimension of the level, the instances of one system together, and the entity systems scoped to the overworld.
- `GameplayCompositionTests` lists the order with the scoped systems unwrapped (the server's level has only the overworld until ADR §302, so the list is the old one).

**Non-goals:**
- **Actors in the Nether and the End.** Mobs, projectiles, lightning and area-effect clouds (the ECS actors) are overworld-only, and so is natural spawning; floor items, experience orbs and falling blocks are the world's own and work in every dimension. A projectile or a lightning bolt would need a dimension in the ECS and in every species system; Nether and End mobs need their pack rows and spawn rules. Until then, throwing a projectile outside the overworld is refused by the item-use path rather than launched into the overworld. This is in the terrain plan's remaining list.
- **Commands that act on actors follow them into the overworld.** `/summon` and the entity selectors run in the overworld's entity systems, whichever dimension the caller stands in; scoping them to the caller's dimension needs actors in every dimension (above).
- **Per-dimension light and weather rules** (no rain in the Nether or the End, no sky light in the Nether). The level's weather is still sent to every player.
- **Per-dimension game rules or time.** They are the level's in BDS too.

**Deferred:** None.

**Verification:** `build/check.sh --full`.

**Status (December 2026):** Shipped. `World/{DimensionHeight,Dimension,WorldColumn,ColumnCodec,World,Level,LightModel,ChunkPayloads}.cs`, `Gameplay/Runtime/DimensionScopedSystem.cs`, `Server/Composition/{GameplayComposition,WorldModule}.cs`, `Gameplay/Replication/PlayerVisibility.cs`, the gameplay files that read the height, `zenith.Tests/DimensionPlumbingTests.cs`.
