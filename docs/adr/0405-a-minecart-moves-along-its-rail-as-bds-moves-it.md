# ADR §405 — A minecart moves along its rail as BDS moves it

> Part of the [decision log](README.md). Code and docs cite this record as `ADR §405`. Step 2 of the mechanics work (minecarts on rails).

**Context:** Zenith's minecart rolled on flat ground with invented numbers: a rider pushed it along their look at 0.06 a tick (steering
it freely), friction took 10 % a tick, and it stopped dead at any unsupported cell. It ignored rails, had no gravity and could only be
summoned by a command. In BDS (Falcon's `MinecartActor::tickMovement`, with its numbers):
- gravity 0.08; on a rail the speed is laid along the rail in the direction it already goes (at most 2), slopes push it down by
  1/128 a tick, it is snapped onto the rail's segment, moved, lifted to the rail's height, gains `0.05 × height lost` in speed going down,
  turns toward the block it enters, then slows by 0.96 a tick empty or 0.997 ridden, with its speed clamped to 0.4 (0.2 in water) and
  multiplied by 0.75 ridden;
- an unpowered golden rail brakes (halves the speed, stops it under 0.03); a powered one boosts it by 0.06 a tick or starts a stopped one
  away from a solid block;
- a rider steers nothing: walking forward (the AuthInput move vector's forward component) only nudges a minecart that has nearly stopped,
  by 0.1 along the rider's look;
- off a rail the speed is clamped to 0.4 and drags by half on the ground and by 5 % in the air;
- a minecart item used on a rail puts a minecart at the rail's centre, 1/16 above it (half a block more on a slope).

**Choice:**
- **`MinecartRails`** is that movement, pure over the world, a position and a velocity: `Step` applies gravity and then
  `MoveAlongRail` (Falcon's `_moveAlongRail`, `railPosition`, `EXITS`) or `MoveOffRail`. Its collision moves the 0.98 × 0.7 box one axis
  at a time against solid cells. `MinecartSystem` calls it once a tick per minecart instead of its old steering and rolling.
- **The rider's forward input reaches the loop.** `PlayerAuthInputPacket` reads the move vector's forward component, `MovementInputState`
  carries it (clamped to −1..1, non-finite reads 0), and `MovementSystem`'s riding branch stores it as `Player.RiderForward`.
- **A minecart item on a rail** is an item use: `UseItemResolver` sends it to `ItemUseSystem`, which checks the rail and the reach, spends
  the item outside Creative and asks the `MobSpawner` for a minecart there.

**Why:** Each number and step is Falcon's reading of BDS; the old numbers had no source. Steering by look was the only way to move a
minecart without rails; with rails it is wrong (BDS minecarts go where the rail goes).

**Invariants:** `MinecartOnRailTests`:
- a pushed minecart is snapped onto a straight rail, keeps its height and slows by 0.96 a tick;
- it follows a curve; it climbs a slope and rolls down faster;
- an unpowered golden rail stops it; a powered one boosts it;
- a rider with no forward input does not move it; walking forward starts it along the rail;
- off a rail it falls to the ground and drags to a stop;
- a minecart item on a rail asks for a minecart at the rail's centre, 1/16 up, and is spent.

`MinecartSystemTests.Interacting_mounts_the_rider_and_walking_forward_starts_the_cart_on_its_rail` replaces the test of the old creep.
`ArchitectureBoundaryTests` pins `MovementSystem` as `RiderForward`'s only writer.

**Non-goals:**
- **Pushing** (`minecraft:pushable_by_entity`'s legacy minecart mode: a player or another minecart pushing one, two minecarts sharing their
  speed) needs the actor push system Zenith does not have.
- **Mobs riding minecarts** (`pull_in_entities`): Zenith's mobs cannot ride anything yet.
- **Chest, hopper, TNT and command block minecarts**: they are not species Zenith has.
- **Activator and detector rails' effects and powering golden rails** wait for redstone (step 4); a powered golden rail already boosts.
- **Step-up and exact block shapes in the collision**: a minecart collides with whole solid cells, as Zenith's other actors do.
- **The rider's seat offset** (−0.2): the rider's authoritative position stays the minecart's, as before (ADR §136).

**Deferred:** None.

**Verification:** `build/check.sh --full`. Not checked against a real client: the ride along a curve and a slope, and the rider's view,
are worth checking in Cinnabar.

**Status (December 2026):** Shipped. `Gameplay/Entities/{MinecartRails,MinecartSystem}.cs`, `Ecs/VehicleOccupancy.cs`,
`Gameplay/Inventory/{ItemUseSystem,ItemCapabilities,ItemNames}.cs`, `Gameplay/WorldInteraction/UseItemResolver.cs`,
`Gameplay/Survival/MovementSystem.cs`, `Packets/PlayerAuthInputPacket.cs`, `Player/{MovementInputState,Player}.cs`,
`Session/Handler/InGameAuthInputHandler.cs`, `Server/Composition/WorldModule.cs`,
`zenith.Tests/{RailTests,MinecartSystemTests,ArchitectureBoundaryTests}.cs`.
