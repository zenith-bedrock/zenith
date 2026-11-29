# ADR §192 — Split the level from the dimension: rules, difficulty and weather are the level's

> Part of the [decision log](README.md). Code and docs cite this record as `ADR §192`. Phase 7 of `plans/codebase-diagnosis-2026-11-28.md`: step 4 of plan 006, before the Nether and End.

**Context:** Measured at `e4e255d`. `World` held two kinds of state:
- **Level-wide:** the game rules, the difficulty and the weather.
- **Per dimension:** the columns, block entities, residency, floor drops, the environment queries and the terrain.

`Player.Level` returned that `World`, so "the level" and "the dimension" were the same object under two names. A second dimension would have had its own rules and its own weather.

**Choice:**
- **`Level` holds what is true for the whole save:** the game rules, the difficulty, the weather and their storage (the rules' load and persist), plus its dimensions. Only the overworld exists, as `Level.Overworld`.
- **`World` is one dimension.** It no longer has rules, difficulty or weather; it has `Level`, the level it belongs to. That mirrors BDS: `Dimension::getLevel()` and `Level::getDimension(id)`. A dimension made without a level (a test, a tool) gets one of its own.
- **`Player.World` is the dimension the player is in, and `Player.Level` is the level.** `ServerContext.Level` is the server's level.
- **Systems that walk columns keep taking a dimension (`World`).** Systems that read a rule, the difficulty or the weather read them from a level: `world.Level`, `player.Level` or `context.Level`.
- **The world's storage stays with the dimension until the Nether and End ADR.** The level reads and writes its rules through the overworld's storage. That ADR decides whether a dimension gets a storage of its own.

**Why:** BDS, PocketMine (a `World` per dimension, with level-wide data in `WorldData`) and Dragonfly (a `World` per dimension, with shared `Settings`) all keep level-wide state out of the dimension. A back-reference from the dimension to its level is BDS's own shape, and it lets code that holds only a dimension (a player's world) reach the level without rules on the dimension.

**Invariants:** `LevelTests`:
- `World` has no public rules, difficulty or weather;
- a world's level has it as its overworld;
- a player's level is its world's level, and the server context's level is the world's.

The game-rule, difficulty and weather tests pass through the level.

**Non-goals:** A second dimension (Nether, End) and per-dimension storage.

**Deferred:** None.

**Verification:** Full suite and Benchmarks build.

**Status (November 2026):** Shipped. `World/{Level,World,WorldEnvironment,LightModel}.cs`, `Player/Player.cs`, `Server/ServerContext.cs`, and every reader of the rules, difficulty or weather (mechanical: `world.X` → `world.Level.X`, and `player.Level` → `player.World` where the dimension was meant).
