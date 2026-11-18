# ADR §179 — Projectiles are configurations; short-lived actors have one owner

> Part of the [decision log](README.md). Code and docs cite this record as `ADR §179`. Written after the fact (plan 005 phase G, `959a6d5`) by plan 006 step 0.

**Context:** Arrows were the only projectile and were coded as such. Splash and lingering potions, tipped arrows and snowballs needed the same flight with different hits, and lightning bolts and area-effect clouds needed actors with no AI that live a few ticks.

**Choice:**
- `ProjectileConfig` (`Gameplay/Entities/ProjectileConfig.cs`) is a copyable record with BDS field shapes (`power`, `gravity`, `impact_damage` with the Hard `hard_arrow` range); `ProjectileSystem` flies every projectile and calls the config's hit callback.
- `TransientActorSystem` (`transient-actor`), behind `ITransientActorSpawner`, spawns and despawns `minecraft:lightning_bolt` and `minecraft:area_effect_cloud`.
- `LightningSystem` (`lightning`) decides strikes; what a struck mob does is its `damageSensor` row (§175).

**Why:** The pack describes these projectiles as one `minecraft:projectile` component with different `on_hit` blocks, so one system with configurations matches it.

**Invariants:** `LightningAndProjectileTests`; the arrow damage range per difficulty.

**Non-goals:** Projectile physics beyond gravity and drag; elytra and tridents.

**Deferred — known debt:** Hit callbacks are closures allocated per shot for tipped arrows and potions; keeping the potion id as data would avoid that. `ProjectileSystem` has a private spatial index while `LightningSystem`, potion splash and `TransientActorSystem` scan every living mob; a shared actor index is plan 006 step 5. The spawner is published through a mutable `ServerServices` property (plan 006 step 1).

**Verification:** `LightningAndProjectileTests`. No real-client run.

**Status (November 2026):** Shipped. `Gameplay/Entities/{ProjectileConfig,ProjectileSystem,TransientActorSystem,LightningSystem}.cs`.
