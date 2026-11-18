# ADR §180 — Item uses are capabilities that return plans

> Part of the [decision log](README.md). Code and docs cite this record as `ADR §180`. Written after the fact (plan 005 phase H, `1af9409`) by plan 006 step 0.

**Context:** Potions (drink, splash, linger), tipped arrows, glass bottles and food effects all start from "use item". Adding them as more branches in the use-item handler would have grown it further.

**Choice:** `ItemCapabilities` (`Gameplay/Inventory/ItemCapabilities.cs`) maps an item to small interfaces: `IConsumableItem`, `IThrowableItem`, `IUsableItem`. Each returns a value plan (`ConsumableUsePlan`, `ThrowableUsePlan`, `UsableBlockPlan`) and mutates nothing; `ItemUseSystem` applies the plan on the game loop. Potions come from `PotionTable` (`data/potions.json`), food effects from `FoodItems`.

**Why:** Plans keep the single-writer rule (the capability decides, the owner writes) and are trivially testable.

**Invariants:** `PotionsAndBrewingTests`.

**Non-goals:** BDS item components in JSON in this step.

**Deferred — known debt:** The capabilities are one more path, not a replacement. `InGameUseItemHandler` still routes food, buckets, flint and steel, throwables, legacy projectiles, hoes, doors, seeds and the brewing stand to different intents, maps some items to blocks in `if`/`else` on the session thread, and reads the world there (`TryPlanUseOnBlock`). `FoodItems` is a C# table while potions and effects are JSON. Plan 006 step 3 makes this the single item-use dispatch.

**Verification:** `PotionsAndBrewingTests`. No real-client run.

**Status (November 2026):** Shipped, partial. `Gameplay/Inventory/{ItemCapabilities,ItemUseSystem}.cs`, `Gameplay/Survival/{PotionTable,FoodItems}.cs`.
