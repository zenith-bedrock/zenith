# ADR §407 — A first redstone circuit, evaluated every second tick

> Part of the [decision log](README.md). Code and docs cite this record as `ADR §407`. Step 4 of the mechanics work (redstone).

**Context:** Zenith had no redstone: dust, levers, buttons and the redstone torch had no block definition (unplaceable), and nothing
powered a lamp, a door or a powered rail, so the golden rail of ADR §405 could never boost. BDS's `CircuitSystem` (read through Falcon's
`CircuitSystem`, `CircuitSceneGraph` and `RedstoneConductivity`) keeps a graph of circuit components, evaluates it every second game tick
(`TICK_RATE` 2): capacitors cache what they read, producers and capacitors are evaluated, then transporters and consumers, and the chunk's
blocks are told their new strength. A torch reads the power its block had before the evaluation, so each torch delays by one.

**Choice:**
- **Placeable components.** Two new block kinds with shapes: `Wire` (redstone dust: stands on a solid block, passable, placed from the
  `redstone` item) and `Attached` (levers and the fifteen buttons: mounted on the clicked face of a solid block, a lever on a floor or
  ceiling along the player's axis; a click toggles a lever's `open_bit` or presses a button). The redstone torch and its unlit form are
  `Torch` rows; the lit lamp drops the lamp. The state keys are `redstone_signal`, `lever_direction`, `facing_direction` and
  `button_pressed_bit`.
- **`RedstoneSystem`** (`redstone`, right after `block-update`) learns its components from the cells the block-update step fanned out this
  tick (`BlockUpdateSystem.ChangedThisTick`), lets a pressed button go after 20 ticks (stone and polished blackstone) or 30 (wood), and
  every second tick asks **`RedstoneCircuit`** for the writes, commits them and tells the clients. Each write is asked of the environment
  policies under a new cause, `EnvironmentCause.Redstone`, so a protected region keeps its blocks as they are.
- **`RedstoneCircuit`** evaluates in BDS's order, producers first from the world as the last evaluation left it, then dust, then consumers:
  - a redstone block, an on lever or button and a lit torch power every component beside them (a torch not its own block); a lever or
    button strongly powers the block it is on, a lit torch the block above it;
  - dust takes 15 beside a producer or a strongly powered block, then one less a block along connected dust (beside it, a step up when
    nothing solid is above, a step down when the side is open); it weakly powers the block under it and the blocks it points into (its
    connections, the far side of a single one, or every side when it has none);
  - a weakly or strongly powered solid block powers the consumers and torches beside it, not dust;
  - a torch goes out when its block was powered at the start of the evaluation;
  - the lamp lights while powered; a golden or activator rail's `rail_data_bit` follows its power, so a powered golden rail boosts a
    minecart (ADR §405); a door, trapdoor or fence gate opens and closes when its power changes, and otherwise keeps what a player did.

**Why:** The evaluation order and the two-tick rate are BDS's, and the power rules are the vanilla ones Falcon encodes. Learning the
components from the block-update step's changed cells reuses the one feed of world changes instead of a second queue in `World`. A full
scene graph with per-component source lists (BDS's) is the right structure for large circuits; this first circuit recomputes every
component it knows each evaluation, which is exact and cheap for the circuits players build by hand, and the graph can replace it behind
the same system when a measured circuit needs it.

**Invariants:** `RedstoneTests`:
- a lever lights a lamp beside it and puts it out again;
- dust carries a redstone block's power one less a block, from 15 to 0 over sixteen blocks, and stores it in `redstone_signal`;
- dust lights the lamp it points into, not a lamp beside its line;
- a torch goes out when a lever powers its block (keeping its facing) and lights a lamp beside it while lit;
- a stone button lets go after 20 ticks;
- a redstone block beside a golden rail sets its power bit;
- a trapdoor opens and closes with its power and otherwise keeps a player's choice;
- levers and buttons mount on the clicked face and need their block; dust needs ground and is passable;
- a policy that denies the redstone cause keeps the lamp as it was.

`GameplayCompositionTests` pins `redstone` after `block-update`; `WorldWriterInventoryTests` lists the circuit's commit as an
environment-policed writer.

**Non-goals:**
- **Repeaters, comparators, observers, pistons, pressure plates, tripwires, target blocks, daylight sensors and the other producers and
  consumers**: each is its own component with its own timing (repeater delay and locking, comparator subtraction and container reading,
  piston pushing rules); none is placeable yet.
- **Powered rails passing power along up to eight rails**, the detector rail detecting minecarts and the activator rail's effects: the rail
  takes power only from beside it.
- **Torch burnout** (a torch toggled too often goes out for a while) and the lamp's off delay.
- **Components in columns loaded from storage.** The system learns components from changes; a circuit saved while powered keeps its saved
  states and is evaluated again once a block in it or beside it changes. BDS adds a chunk's components when it loads; Zenith's residency
  step has no per-block hook for it yet.

**Deferred:** None.

**Verification:** `build/check.sh --full`; `bedrock-data manifest` for the edited `block_definitions.json`. Not checked against a real
client: the dust's look follows `redstone_signal`, which the client renders itself.

**Status (December 2026):** Shipped. `Gameplay/WorldInteraction/Redstone/{RedstoneCircuit,RedstoneSystem}.cs`,
`Gameplay/WorldInteraction/{BlockUpdateSystem,UseItemResolver}.cs`, `World/Shapes/RedstoneShapes.cs`,
`World/{BlockCatalog,BlockShapes}.cs`, `World/States/StateKeys.cs`, `Gameplay/Inventory/ItemNames.cs`,
`Server/Composition/WorldModule.cs`, `data/{block_definitions,manifest}.json`, `zenith.Tests/{RedstoneTests,GameplayCompositionTests}.cs`.
