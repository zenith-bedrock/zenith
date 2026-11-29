# ADR §189 — Give the world two block layers, items typed enchantments, projectiles fire, blocks contact effects and containers a machine port

> Part of the [decision log](README.md). Code and docs cite this record as `ADR §189`. Foundations asked for after phase 5 of `plans/codebase-diagnosis-2026-11-28.md`, before phase 6.

**Context:** Measured at `cc0654e`. Phase 5 left five things out because the base could not express them:
- A campfire in water: the world kept one block per cell, so a block could not hold water.
- Silk touch: an item's enchantments were opaque NBT that nothing read.
- A flaming arrow lighting a campfire: projectiles had no fire state.
- The soul campfire's higher damage: block contact was hard-coded in `Burning` as "fire sets you alight".
- Hoppers, and the furnace experience a hopper leaves behind: containers could only be filled and emptied through a player's window.

**Choice:**
- **Two block layers per cell** (F1), as Bedrock stores and sends them.
  - `BlockLayer.Main` is the block. `BlockLayer.Liquid` is the water it holds, or nothing.
  - `WorldColumn` keeps the liquid layer as sparse sections. The column codec (v3) saves it; v1 and v2 blobs still load.
  - A subchunk is sent with a second storage when its liquid layer holds anything, and `SendUpdateBlock` takes a layer.
  - `World.TrySetLiquid` writes water only into a block that can hold it. `World.FluidAt` is the fluid a cell has in either layer.
  - A main-layer write keeps the layers consistent. When a block that held water is replaced by air, the water becomes the cell's block. When it is replaced by a block that cannot hold water, the water is gone.
  - Which blocks hold water, which ones flowing water breaks or washes off with their loot, and which ones stop the flow all come from BDS. The dump asks the script API for every block type and the answers are in `vanilla_blocks.json`.
- **Typed enchantments** (F2). The enchantment list, each one's max level and the enchantments each item accepts come from BDS (`vanilla_items.json`).
  - Numeric wire ids are a protocol fact: `enchantment_ids.json` is hand-authored from PocketMine's table and checked against the enchanted books in the BDS creative capture.
  - A stack's enchantments are read from and written to its user-data NBT (`ench`), so they keep travelling and persisting as they already did.
  - Block loot takes the breaking tool's enchantments, and a definition can name what silk touch drops instead.
- **Projectiles carry fire** (F3). A projectile has a burning time; it catches fire from fire or lava it flies through, and clients see the on-fire flag. A body it hits is set alight.
  - A block it hits is offered to `IProjectileBlockHit` handlers with the projectile's state. That handler is where a burning arrow will light a campfire.
- **Block contact effects are data** (F4). A block definition may declare `contact`: the burning time it sets, the damage it deals and how often, its cause, and a state condition such as "while not extinguished".
  - One contact step applies them to players and mobs. Fire, the campfire and the soul campfire are rows, and the soul campfire deals its own damage.
- **Containers have a machine port** (F5). A container may expose `IItemPort`: which slots a machine may insert into or extract from through each face, under the same per-slot rules as the window.
  - The furnace follows vanilla: the top feeds the ingredient, the sides the fuel, and the bottom takes the output. The chest and the brewing stand follow their vanilla faces too.
  - A machine's change reaches every viewer and persists. Experience stays in the furnace when a machine takes its output.

**Why:** Each of the five features needs its foundation first, and the foundations touch storage, wire, data and the container contract that later blocks build on. The references:
- **Layers:** PocketMine and Dragonfly keep the same two layers. Dragonfly's `World.Liquid`/`SetLiquid` keep them consistent the way described above.
- **Enchantments:** Dragonfly's item enchantments are typed over the same NBT.
- **Machine port:** PocketMine's hopper asks the target inventory per face.

**Invariants:** Tests: BDS decides which blocks hold water; only such a block takes water, and only water; the water stays when its block goes and is gone under one that cannot hold it; the liquid layer survives a save and old blobs load; a subchunk holding water is sent with two storages; a body in a waterlogged block is put out. (F2–F5 add theirs as they land.)

**Non-goals:** The features themselves: waterlogging by bucket, water flowing around held water, flaming-arrow ignition, hoppers, barrels, shulkers and anvils. Each is now an implementation over these foundations.

**Deferred:** None.

**Verification:** Full suite and Benchmarks build; `bedrock-data refresh --check` passes. A new BDS dump supplied the water facts and enchantments: the dump pack now waits for a writable chunk before the gravity probe.

**Status (November 2026):** Proposed.
