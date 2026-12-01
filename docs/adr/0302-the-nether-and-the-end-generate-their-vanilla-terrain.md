# ADR §302 — The Nether and the End generate their vanilla terrain

> Part of the [decision log](README.md). Code and docs cite this record as `ADR §302`. After ADR §301 (a world per dimension); travel is ADR §303.

**Context:** With a world per dimension (ADR §301), the Nether and the End need generators. The brief for this step: start simple but correct — the Nether's bedrock floor and roof, netherrack and the lava sea; the End's island and its obsidian pillars.

There is no BDS data for terrain shape: it is engine code. Falcon ports it from the game, and its Nether and End terrain passes are short and self-contained:
- **The End** (`TheEndGenerator`): one `std::mt19937` seeded with the low 32 bits of the level seed draws two 16-octave and one 8-octave legacy Perlin stacks, then a simplex noise for the outer islands. A 3×33×3 density grid per chunk, biased by the central island's cone (and any outer island within 12 chunks beyond 64 chunks from the origin), interpolated to 8×4×8 cells; end stone where the density is positive. The biome is `minecraft:the_end`.
- **The spikes** (`EndSpikes`): ten obsidian cylinders on a ring of radius 42, their sizes shuffled by a twister seeded with the low 32 bits of the seed; radius `size/3 + 2`, height `size*3 + 76`; sizes 1 and 2 caged in iron bars; the air above y 66 cleared; an infiniburn bedrock block on top for the crystal.
- **The exit portal** (`EndPodiumObject`): a bedrock bowl at the island's top at the origin, end portal blocks inside once the dragon is dead, a four-block bedrock pillar with four torches.
- **The Nether** (`NetherGenerator`): the same twister draws 16-, 16- and 8-octave stacks (then the surface noises), a 5×17×5 density grid per chunk with the game's per-layer offsets and the top three layers forced down, interpolated to 4×8×4 cells; netherrack where positive, lava at or below y 31 where not. The surface builder's first pass lays bedrock: for each column, from a twister seeded with `-245998635·z − 1724254968·x` (uint32), the floor from y 0 up to 1..4, then the roof from y 127 down by 0..4.

**Choice:**
- **A port of those passes, in Zenith's shape.** `World/Noise/LegacyNoise.cs` holds the twister (`MersenneTwister`, MT19937), the legacy Perlin octave and stack (`LegacyPerlinOctave`, `LegacyPerlinNoise`) and the 2D simplex (`LegacySimplexNoise`), all float as Falcon's. `NetherTerrainProvider` and `EndTerrainProvider` are `ITerrainProvider`s that build a column at a time with `GeneratedColumn`.
  - A spike or the exit portal crosses chunk borders: each column writes only its own cells of them, so a column is still generated alone, in any order.
  - The Nether's four noise scales are Falcon's exact bit patterns (one unit off the nearest float of the decimal values).
- **Biomes:** the Nether is `minecraft:hell` (Nether Wastes, id 8) everywhere and the End `minecraft:the_end` (id 9). A test checks both ids against the BDS biome definition list (`join/biome_definitions.json`), where they sit at those positions.
- **The exit portal is lit from the start.** Zenith has no dragon fight, so the End is generated as the game leaves it after the dragon's death: the way home is open. This is a deliberate difference from a fresh BDS End.
- **Where a player stands:** the End's `SampleSpawnFeetY` is the arrival platform's top (y 50, ADR §303); the Nether's is the lowest standing room above the lava sea in that column.
- **They belong to generator version 1** (ADR §300). Worlds of that version had no Nether or End columns before this change, so no stored terrain changes shape. A later change to either generator is a new version.
- **The server makes the three dimensions at boot**, sharing the world storage (their columns are keyed apart, ADR §300), the worker count and the diagnostics. The flat overworld (`world.terrain: flat`) still gets the vanilla Nether and End, as a BDS flat world does.

**Why:** The shape of the Nether and the End is part of what a vanilla player expects to find, and the game's own algorithm is the only definition of it. Porting Falcon's pass, which follows the game's draw order, gives the same terrain for the same seed as far as Falcon matches the game; a hand-made noise would only look similar. The passes are small enough to port whole, with their draw order.

**Invariants:**
- `NetherEndTerrainTests`:
  - the twister matches the reference MT19937 outputs (seed 5489: 3499211612, 581869302, …; the 10000th draw 4123659995);
  - a Nether column has bedrock at y 0 and y 127 in every column, bedrock no higher than y 5 and no lower than y 123 from the floor and roof passes, only bedrock, netherrack, lava and air, lava only at or below y 31, and the biome 8;
  - the same seed gives the same Nether and End columns; another seed differs;
  - the End has end stone at the origin's island and none near (1000, 0); its top at the origin is between y 40 and 80; the exit portal stands on it with end portal blocks around a bedrock pillar;
  - the ten spikes stand on the ring of radius 42 with heights 76..103, two caged; a spike column is obsidian up to its height with infiniburn bedrock on top;
  - the biome ids 8 and 9 are `minecraft:hell` and `minecraft:the_end` in the BDS biome list; the Nether's spawn feet stand on netherrack above the lava sea.

**Non-goals:** (each is in the terrain plan's remaining list, `plans/terrain-2026-12-01.md`)
- **Nether biomes** (soul sand valley, crimson and warped forests, basalt deltas) and **their surfaces**: the biome source and the surface builder's per-biome layers (soul sand, gravel and soul soil patches). The Nether is all Nether Wastes netherrack.
- **Nether carvers, features and structures:** caves, glowstone, quartz, gold and ancient debris, fire, lava springs, fortresses, bastions, ruined portals.
- **End features and structures:** chorus plants, the small end islands' decoration, end gateways, end cities.
- **The dragon fight** (the dragon, the crystals on the spikes, the respawn ritual, the gateway spawned by a kill).
- **Byte-exact equality with BDS.** Falcon's port is the reference; Zenith has no BDS capture of a Nether or End chunk to compare against. A golden test against a captured BDS column is in the plan's remaining list.

**Deferred:** None.

**Verification:** `build/check.sh --full`.

**Status (December 2026):** Shipped. `World/Noise/LegacyNoise.cs`, `World/{NetherTerrainProvider,EndTerrainProvider,TerrainProviders,KnownBlock,Blocks}.cs`, `Server/ZenithServer.cs`, `zenith.Tests/NetherEndTerrainTests.cs`.
