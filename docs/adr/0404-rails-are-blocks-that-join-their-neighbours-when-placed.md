# ADR §404 — Rails are blocks that join their neighbours when placed

> Part of the [decision log](README.md). Code and docs cite this record as `ADR §404`. Step 2 of the mechanics work (minecarts on rails).

**Context:** The phase 9 audit found that minecarts ignore rails; in fact Zenith had no rails at all. The four rail blocks
(`minecraft:rail`, `golden_rail`, `detector_rail`, `activator_rail`) had no row in `block_definitions.json`, so they were unsupported:
not placeable, not breakable. Their shape is the `rail_direction` state (0..9 for the plain rail, 0..5 for the other three, which also
have `rail_data_bit`). How BDS chooses it is not in the pack; Falcon's `BaseRailBlock` reproduces it:
- a rail stands on a solid block;
- on placement it looks at the rails on its four sides, on its level, one up and one down, keeps those not already joined at both ends,
  and joins them by fixed rules (one neighbour, two, three or four, with the plain rail preferring curves), turning each neighbour toward
  itself; a rail one block up makes the new rail ascend toward it;
- only the plain rail curves; the others take a straight shape instead;
- a rail does not reshape later when its neighbours change.

**Choice:**
- **`BlockKind.Rail`** with a **`RailShape`**: it needs `rail_direction`, stands only on a solid block (re-checked on every neighbour
  change by the existing block-update step, so a rail whose support goes breaks), is passable, and on placement reports the new rail's
  shape and its neighbours' turns as `BlockWrite`s. The rules are Falcon's `onPlacing`, `connectSingle` and `connectPair`, in its order,
  reading the turns already decided in the same placement back as Falcon's immediate writes would be read.
- **`StateKeys.RailDirection`** and **`StateKeys.RailData`** name the two states.
- **Four `Rail` rows in `block_definitions.json`.** Their dig and loot already come from BDS (`vanilla_blocks.json`, ADR §186).

**Why:** A rail's shape decides where a minecart goes, so it must be BDS's, and Falcon is the only reference that encodes BDS's choice.
Recomputing a rail from its neighbours on every change (the `WallShape` model) would differ from BDS: placing a rail next to a finished
curve does not straighten it.

**Invariants:** `RailTests`:
- the four rails are placeable, passable and stand only on solid ground;
- a lone rail runs north-south; a second beside it turns both east-west, and a third extends the line;
- a rail between one to the south and one to the east curves south-east, and turns the east one;
- a powered rail in the same place does not curve;
- a rail beside a higher one ascends toward it;
- a rail already joined at both ends is not turned by a new one.

**Non-goals:**
- **Power.** `rail_data_bit` is read (a powered golden rail boosts, ADR §405) but nothing sets it until redstone exists (step 4 of the
  mechanics work), and the detector rail does not detect yet: both are redstone.
- **The cauldron as a rail's support** (Falcon allows it): Zenith has no cauldron block.
- **Rails in the creative inventory or recipes** are already whatever the BDS data gives; nothing here changes them.

**Deferred:** None.

**Verification:** `build/check.sh --full`; `bedrock-data manifest` for the edited `block_definitions.json`. Not checked against a real
client: the rail's look follows its state, which the client renders itself.

**Status (December 2026):** Shipped. `World/Shapes/RailShape.cs`, `World/{BlockCatalog,BlockShapes}.cs`, `World/States/StateKeys.cs`,
`data/{block_definitions,manifest}.json`, `zenith.Tests/RailTests.cs`.
