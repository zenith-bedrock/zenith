# ADR §196 — The client ports speak the domain, not the wire

> Part of the [decision log](README.md). Code and docs cite this record as `ADR §196`. Phase 8c of `plans/codebase-diagnosis-2026-11-28.md` (S10).

**Context:** Measured at `b94252d`. `ClientPorts` is already split by feature (Entity, Inventory, World, Chat, Ui), but four parameters made gameplay speak the wire:
- **Movement flags.** `SendMoveActorAbsoluteRaw(..., byte flags)` and `RawActorPose.Flags` took the MoveActorAbsolute flag byte. Gameplay wrote `onGround ? (byte)1 : (byte)0` in four places; "on ground" is the only flag it ever sets.
- **Container window types.** `SendBlockContainerOpen` and `SendContainerClose` took Bedrock's window-type byte. Every container carried that number (`IBlockContainer.WindowType`). The furnace table typed `2`, `27` and `28` next to its cook times.
- **Swing source.** `SendAnimateSwingArm(..., string? swingSource)` took the animation's swing-source string. Gameplay passed `"attack"`, `"mine"`, `"build"` and `"projectile"` as literals in 13 places.
- **Effect id.** `SendMobEffect(..., int effectId)` took the effect's wire id, which every caller produced as `(int)type` from the `EffectType` it already had.

**Choice:**
- **Movement:** `bool onGround` on the port and `RawActorPose.OnGround`. The entity protocol turns it into the flag byte.
- **Containers:** a `WindowKind` (`Inventory`, `Chest`, `CraftingTable`, `BrewingStand`, `Furnace`, `BlastFurnace`, `Smoker`), the window a container shows. The container's own `ContainerKind` (ADR §188) has one furnace kind; the window differs for each furnace, because the client shows each its own window. A container says which window it shows (`IBlockContainer.Window`, `FurnaceType.Window`), and the inventory protocol maps that to Bedrock's window type. Window ids stay on the port: gameplay allocates one per open (ADR §188), so they are a domain handle.
- **Swing:** an `ArmSwing` (`Attack`, `Mine`, `Build`, `Projectile`) on the port and on `BlockEditIntent.SwingOnApply`. The entity protocol maps it to the swing-source string.
- **Effects:** `SendMobEffect` takes the `EffectType`.

**Why:** A port is the contract gameplay owns (dependency inversion, ADR §184). A wire byte or string in it means every feature has to know the wire value, and a typo (`"atack"`) compiles. Dragonfly's `session` package keeps the same split: world code passes domain values, for example `world.Entity` and `item.Stack`, and the session translates them.

**Invariants:** `ClientPortVocabularyTests`:
- no port member takes a parameter named like a wire knob (`flags`, `windowType`, `swingSource`, `effectId`);
- each `WindowKind` and `ArmSwing` maps to exactly the wire value that was sent before, so the wire is unchanged.

**Non-goals:**
- `InventoryContainerMap`'s container ids and slot offsets, which translate inventory requests.
- `WireTouch`, the client's own coordinates that the stack response must echo.

**Deferred:** None.

**Verification:** Full suite and Benchmarks build. The wire-value test pins every mapping to the old literals.

**Status (November 2026):** Shipped. `Gameplay/Ports/{ClientPorts,ClientVocabulary}.cs`, `Protocol/{EntityProtocol.Movement,EntityProtocol.Feedback,InventoryProtocol}.cs`, the containers in `Gameplay/Inventory/`, `Gameplay/Inventory/Furnace/FurnaceData.cs`, `Player/BlockEditIntent.cs`, and the callers.
