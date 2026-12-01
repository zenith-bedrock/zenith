# ADR §406 — Enchantments act on hits, weapons, bows, wear and digging

> Part of the [decision log](README.md). Code and docs cite this record as `ADR §406`. Step 3 of the mechanics work (enchantments).

**Context:** ADR §174 left enchantments out of the body model, and ADR §189 gave stacks typed enchantments (names, ids and max levels from
BDS, the `ench` NBT list) without effects: only Silk Touch and Fortune acted, on block loot. An enchanted sword, armour piece, bow or
pickaxe did what a plain one did. Falcon reads BDS's rules for each:
- **`ArmorProtection`:** after the armour points, each worn piece adds an enchantment protection factor `floor((6 + level²) × m / 3)`
  with m 0.75 for Protection (any hit), 1.25 Fire Protection (fire and lava), 2.5 Feather Falling (falls), 1.5 Blast Protection
  (explosions) and 1.5 Projectile Protection (projectiles); the total, capped at 25, is scaled by a random 50–100 %, rounded up, capped at
  20, and takes 4 % a point.
- **`Actor::getMeleeEnchantmentBonus`:** 1.25 a level of Sharpness, 2.5 a level of Smite on the undead and of Bane of Arthropods on
  arthropods, added to the weapon's damage before Strength, Weakness and the critical bonus. Fire Aspect sets the target alight for 4 s a
  level.
- **`BowItem` and `CrossbowItem`:** Power adds `0.5 × level + 0.5` to the arrow's damage per unit of speed; Flame launches it alight;
  Infinity keeps the arrow (which then gives nothing back); Quick Charge takes 5 ticks a level off the crossbow's 25; Multishot adds two
  arrows 10° to each side that only a Creative player may pick up.
- **`ItemDurability::_rollUnbreaking`:** each point of wear lands with a 1 in (level + 1) chance, for any durable item.
- **`BlockActionHandler`:** Efficiency adds `level² + 1` to an effective tool's speed when the tool can harvest the block.

**Choice:**
- **`EnchantmentEffects`** holds those rules over stacks: `AfterProtection`, `MeleeBonus`, `FireAspectTicks`, `WearAfterUnbreaking`.
  `ItemEnchantments.LevelOf(stack, name)` reads a level by name and costs nothing for a stack with no user data.
- **Protection is a damage stage** (`DamageStage.Protection`, player only, right after `armor`): a hit no piece protects against skips
  it, so existing breakdowns are unchanged. The void and starvation bypass it, as they bypass armour (Falcon applies it only to hits that
  apply armour).
- **`PlayerMeleeDamage.Resolve`** takes the target's families and adds the enchantment bonus; the mob path passes the species' families,
  the player path none. **Fire Aspect** sets a player target alight on a landed hit.
- **`RangedWeaponSystem`** applies Power, Flame, Infinity, Quick Charge (`RangedWeapons.CrossbowChargeTicks`) and Multishot.
- **`ItemWear.Apply`** rolls Unbreaking for every wear path (weapons, tools, armour, shields, bows, crossbows).
- **`BreakDuration`** adds Efficiency.

**Why:** Each rule is Falcon's reading of BDS, and each lands where the existing rule it modifies already lives, so no path gets a second
copy: armour and the totem were already stages (ADR §225), the weapon damage one function, the wear one function.

**Invariants:** `EnchantmentEffectTests`:
- Protection IV on one piece takes exactly 12–20 % of a hit; Feather Falling IV only falls, 36–72 %; nothing protects from the void;
- Protection runs as a stage after armour;
- Sharpness counts on any target, Smite and Bane only on theirs; a Sharpness IV iron sword hits for 12; Fire Aspect II burns 160 ticks;
- Unbreaking III lets a quarter of the wear through;
- Efficiency V on an iron pickaxe digs stone in 2 ticks instead of 8;
- Power V adds 3 to the arrow's multiplier; Quick Charge III loads in 10 ticks.

`BowTests` (Infinity keeps the arrow, Flame launches it alight) and `CrossbowTests` (Multishot shoots three, one pickable).
`DamageStagesTests` pins the new stage in its place.

**Non-goals:**
- **Knockback and Punch.** A hit's knockback is a fixed push on each path (`PlayerDamage.ApplyKnockback` for players, the species'
  knockback profile through `KnockbackSystem` for mobs); an enchantment strength needs a strength on those pushes, and the mob one belongs
  to the mob work's knockback code, which this work does not change. They are recorded for that work.
- **Fire Aspect on a mob.** The mob melee path (`DamageableActorCombat`, the mob core) carries no living-body handle to set a mob alight;
  adding one changes the mob core, which belongs to the mob work.
- **Piercing.** A piercing arrow passes through bodies and must not strike the same body on its next step; the swept hit (ADR §401) has no
  memory of the bodies an arrow passed.
- **The enchanting table and the anvil.** They need the enchanting and anvil windows, the `PlayerEnchantOptions` packet and the player's
  enchantment seed, the item stack request's optional craft action, BDS's enchantability and cost tables (not in the behaviour packs or the
  dump) and the anvil's repair and rename rules. That is a feature of its own; until it exists, enchanted items come from the creative
  inventory, commands or loot.
- **Thorns, Respiration, Aqua Affinity, Depth Strider, Frost Walker, Soul Speed, Swift Sneak, Mending, Looting, Loyalty, Riptide,
  Channeling, Impaling, the curses and the mace's** need systems Zenith does not have (thorns retaliation, underwater breath and speed,
  experience mending, trident throwing, the mace) or, for Looting, a loot table rule; each is a later step.
- **The quick-charge sounds** (`crossbow.quick_charge.*`): the crossbow plays its plain loading sounds.

**Deferred:** None.

**Verification:** `build/check.sh --full`. Not checked against a real client.

**Status (December 2026):** Shipped. `Gameplay/Survival/{EnchantmentEffects,DamageStages,DamagePipeline,PlayerMeleeDamage}.cs`,
`Gameplay/Entities/{PlayerMeleeSystem,DamageableActorCombatCore}.cs`, `Gameplay/Inventory/{RangedWeapons,RangedWeaponSystem,ItemWear}.cs`,
`World/{Enchantments,BreakDuration}.cs`, `zenith.Tests/{EnchantmentEffectTests,BowTests,CrossbowTests,DamageStagesTests}.cs`.
