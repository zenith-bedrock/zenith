# ADR §231 — Mobs walk a path from their pack's navigation

> Part of the [decision log](README.md). Code and docs cite this record as `ADR §231`. Pathfinding of `plans/architecture-2026-12-01.md` phase 10d.

**Context:** After ADR §229 and §230, a chasing mob stepped straight at its target and, when blocked, slid to either side (`GroundMobBody.ChaseTarget`). It could not walk round a wall, leave a pit by its ramp or cross a gap. It walked into lava, fire and cactus, and a skeleton walked into the sun. Nothing read the pack's navigation component.

In the BDS pack, every walking species has one:
- **zombie:** `navigation.walk` with `can_pass_doors`, `can_break_doors`, `is_amphibious`;
- **skeleton:** `avoid_sun`, `avoid_water`, `is_amphibious`;
- **creeper:** `can_path_over_water`;
- **spider:** `navigation.climb` with `can_path_over_water`;
- **iron golem:** `avoid_water`, `avoid_damage_blocks`, and `minecraft:preferred_path` (block costs, `jump_cost` 5, `default_block_cost` 1.5);
- **cow, villager:** `avoid_water`, `avoid_damage_blocks`, `can_open_doors` and so on.

Falcon runs these with three pieces:
- **`PathOptions::read`:** the component's flags, plus the annotations, `flee_sun` and `preferred_path`.
- **`PathFinder` with `NodeEvaluator`:**
  - A* over block cells: four straight moves (cost 10), four diagonals (14, only level and with both straight moves open), a straight move that steps up one block or drops to standable ground, and vertical moves beside a wall for climbers;
  - 100 node expansions a search, 4 searches a tick for the whole server, a partial path to the closed node nearest the target;
  - a per-search cell cache, and path smoothing with an eight-node lookahead over a quarter-block straight-line test (`hasBarrier`).
- **`PathNavigation` with `MeleeAttackGoal`'s re-path rules:**
  - re-path when the target's block changes, or every 4 to 11 ticks once the path is done;
  - drop a partial path that gains less than a block;
  - 40 ticks without moving is stuck: re-path, and stop after three.

Zenith's mover (`GroundMobMovement`) moves a point body kinematically. A move is allowed when the cells of the body at the destination are free, stepping up one block when the cells above both ends are free. Walking off a ledge is allowed, and gravity takes over. A body floats up through water to its surface.

**Choice:**
- **`bedrock-data pack-tables` writes `navigation` into the rows that chase:** the zombie, skeleton, creeper, spider and golem (Zenith's choice, marked by the row). From the species' navigation component (`navigation.walk`, `navigation.generic` or `navigation.climb`, the first present in Falcon's order), the tool writes:
  - `climbs` (`navigation.climb`);
  - `avoidWater`, `avoidSun` (or `behavior.flee_sun`) and `avoidDamageBlocks`;
  - `canPathOverWater`, and `swims` (`can_swim` or `is_amphibious`);
  - `canPassDoors` (true by default), `canOpenDoors` (or `annotation.open_door`), `canBreakDoors` (or `annotation.break_door`) and `canJump` (true by default);
  - `maxFallBlocks` (`preferred_path`'s `max_fall_blocks`, 3 by default, which is also Falcon's drop limit without one);
  - `preferredPath` (`default_block_cost`, `jump_cost`, and each listed block's cost).

  A species with another navigation (swim, fly, hover, float) fails the run.
- **`NavigationProfile` in `MobDefinition`** holds those fields.
- **`PathFinder` ports Falcon's search and node evaluator over Zenith's body rules:**
  - **Cells:**
    - a cell is solid when it blocks movement (`Blocks.BlocksMovement`), so open doors, gates and plants are free and closed doors are solid;
    - water and lava come from the block's fluid;
    - a cell is damaging when it is lava, or one of the blocks Falcon's `getPathHazard` calls damaging: cactus, magma, sweet berry bush, fire and soul fire;
    - fences, fence gates and walls are never ground;
    - doors are marked for `can_pass_doors`;
    - each block state is classified once per finder, and each cell once per search.
  - **The body** is `ceil(collision height)` cells tall, as the mover now checks: a spider fits a one-block gap, the golem needs three. A step up also needs the room above the cell it leaves, as the mover does.
  - **Standing:**
    - a node is standable on solid ground or on water, never on lava or a fence;
    - water ground is refused when the species avoids water and is not in water;
    - feet in water stand only in the top water cell, because Zenith's walkers float up to the surface; that too is water to a species that avoids it;
    - its body cells are free, not lava, not damaging when the species avoids damage, not a door when it cannot pass doors, and not in the sun when it avoids the sun now;
    - avoiding the sun applies in the day (world time below 12000), with no rain, when the mob is not already in the sun; "in the sun" is `LightModel.SeesSky`.
  - **Costs:** wading water costs 20 per cell for a species that neither paths over water nor swims; a damaging cell costs 80; a preferred-path species pays its ground cost per cell and its jump cost per step up.
  - **Moves:** the climbers' vertical moves beside a wall; Falcon's diagonals, which also require the two straight cells to be level, so a point body never cuts a corner; drops to the fall limit.
  - **Budgets:**
    - a search expands at most 16 nodes per block of follow range (the Java edition's sizing, because BDS's own number is not in the pack and Falcon's 100 cannot walk round a ten-block wall), at most 1024;
    - a finder starts at most four searches a tick (Falcon's `MAX_SEARCHES_PER_TICK`);
    - composition shares one finder between all species, so the four are the world's.
  - **No allocation:** nodes, heap, node index, chain and cell cache are arrays made once; a path is a value type with sixteen inline waypoints (`MobPath`). A longer route is cut there and planned again from its end.
- **`MobNavigator`** is one per species, with a `NavigationState` component per mob.
  - **Re-path:** a target in a new block re-paths at once when the timer (4 to 11 ticks) has run out, else when it runs out; a finished path re-paths when the timer runs out. This throttles a target that changes block every tick to one search per timer.
  - **Direct line:** a straight walkable line to the target (`hasBarrier` negated) is the whole path, with no search and no budget used.
  - **No budget:** when the tick's searches are spent, the mob keeps walking its old path and tries next tick.
  - **Following:** a step toward the current waypoint, reaching it within the step, stopping where the bodies touch (ADR §229). A climber blocked below a higher waypoint climbs the wall at its step, and gravity leaves it there that tick.
  - **Unreachable and stuck:** Falcon's rules: a partial path that does not gain a block is dropped and the mob waits; 40 still ticks re-path; after three re-paths for the same target block it gives up until the target moves.
  - **Randomness:** the re-path timer draws from its own random, not the species' seeded one, so a species' other draws (a skeleton's spread) are unchanged.
  - **Unknown columns:** cells of columns that are not resident read as the unknown edge (solid), through `World.TryGetBlock`, so a search never loads a column and never paths into one.
- **What uses it:** `MobChase.Melee` (zombie, spider, creeper, golem) and the ranged follow (skeleton) move through the navigator. The skeleton's hold and the creeper's swell stop it. `GroundMobBody.ChaseTarget`'s side-step is removed.
- **Benchmark:** `PathfindingBenchmarks` in `zenith.Benchmarks` measures searches a second and bytes allocated for an open field, a wall detour, a maze and an unreachable target.

**Why:**
- The navigation options are BDS's data, so reading them makes a skeleton keep to the shade and a golem keep out of water by data.
- Porting Falcon's search and its navigation rules brings the partial path, the stuck watch and the re-path timer, which a plain A* would have to invent.
- Bounded searches, a shared per-tick budget, the direct-line shortcut and allocation-free storage keep the cost flat as mobs multiply. The benchmark makes that a measured claim.
- The alternative, keeping the side-step and adding A* only when stuck, would leave the side-step's failures (walls, pits, hazards) in the common case.

**Invariants:**
- `PathfindingTests`:
  - a zombie walks round a wall to a player behind it;
  - it steps up a block and drops down a ledge on the way;
  - it refuses a drop deeper than three blocks;
  - a skeleton keeps out of water where a creeper paths over it;
  - a golem keeps off a magma strip that a zombie crosses at a cost when the way round is long;
  - lava is never walked into;
  - a spider climbs a wall that a zombie must walk round;
  - a closed door is a wall and an open one is a way;
  - unknown columns are not entered;
  - a target in a sealed box gives a partial path that is dropped, and the mob waits;
  - a moving target re-paths at most once per timer;
  - the fifth search in a tick waits for the next one;
  - a skeleton in shade will not path into sunlight by day;
  - a search allocates nothing (measured with `GC.GetAllocatedBytesForCurrentThread`).
- `MovementFromPackTests` and the species tests still pass: the open-field chase is the same straight walk. `ZombieSystemTests`' side-step test becomes "walks round an obstacle put in its way": the block goes down after the path was planned, and the zombie re-plans after 40 blocked ticks, as Falcon's navigation does, so it runs 80 ticks and checks the zombie got past.
- Running `pack-tables` twice gives byte-identical files.

**Non-goals:**
- **Opening and breaking doors.** The flags are read, but a closed door is solid for every species. Zenith has neither Falcon's `OpenDoorGoal` nor its `BreakDoorGoal`, and treating a closed door as a way without them leaves a mob pressing against it. The villager, the one species that opens doors, strolls and does not path.
- **Climbing ladders and vines.** Zenith's body collision treats ladders and vines as solid (`Blocks.IsSolid`), so no body can be in their cell. Climbing them needs that World rule changed first. Only `navigation.climb` (wall climbing) is ported.
- **Swimming through water.** Zenith's ground mobs float to the surface (`GroundMobMovement.ResolveVertical`), so `swims` (amphibious, `can_swim`) only lifts the wading cost; paths run over the surface, never under it.
- **Wide bodies.** The mover is a point, so the search checks the column under the body's centre. Falcon's box test for wider bodies has nothing to match.
- **Strolling.** The cow's and villager's `random_stroll` keeps its own wander (ADR §229), and does not path.
- **Waterlogged blocks' water.** Cells are read from the main layer only. A waterlogged block is solid anyway; a non-solid waterlogged block reads as dry.
- **`can_path_from_air`, `can_sink`, `can_breach`, `can_walk_in_lava`, `avoid_portals`, `blocks_to_avoid`.** No species Zenith runs sets them to anything that changes its walk; the tool fails a row that does.

**Deferred:** None.

**Verification:** `build/check.sh --full`; `pack-tables` run twice gives byte-identical files; `zenith.Benchmarks --filter *Pathfinding* --job short --inProcess`, on a heavily loaded machine (three builds running beside it, so the times are pessimistic):

| Case | Mean | Per second | Allocated |
|------|-----:|-----------:|----------:|
| Open field, straight-line check (16 blocks) | 3.4 µs | ~290,000 | 0 |
| Wall detour (nine-block wall) | 94 µs | ~10,600 | ≤ 2 B (measurement rounding; `A_search_allocates_nothing` asserts 0) |
| Maze (three staggered walls) | 161 µs | ~6,200 | ≤ 2 B |
| Unreachable (budget spent, partial path) | 284 µs | ~3,500 | ≤ 2 B |

The worst tick is four unreachable searches, about 1.1 ms of the 50 ms tick. Most chases are straight-line checks, which use no search.

**Status (December 2026):** Shipped. `tools/bedrock-data/Commands/PackTablesCommand.cs`, `data/{mobs,manifest}.json`, `Gameplay/Entities/{PathFinder,MobPath,MobNavigator,MobChase,MobCore,MobDefinition,GroundMobBody,GroundMobMovement,ZombieSystem,SpiderSystem,CreeperSystem,SkeletonSystem,GolemSystem}.cs`, `Server/Composition/EntityModule.cs`, `zenith.Tests/PathfindingTests.cs`, `zenith.Benchmarks/PathfindingBenchmarks.cs`.
