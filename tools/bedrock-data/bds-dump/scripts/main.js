// Prints what a stock BDS knows about every item and block type, one JSON object per console line prefixed with ZDUMP|.
// Read by `bedrock-data vanilla-dump` (tools/bedrock-data/README.md). Runs once, a few ticks after the world loads; needs no player.
import * as mc from "@minecraft/server";

const emit = (kind, value) => console.warn("ZDUMP|" + kind + "|" + JSON.stringify(value));
const LOOT_SAMPLES = 32;
// Bare hand gets more samples: a block whose only drops are rare (a leaf's sapling) must still show that the hand drops something.
const HAND_SAMPLES = 128;
// Gravity probe: every block is set a few cells above the flat world's ground, inside a ticking area; after a while, the ones that
// landed on the ground (the same block type one cell above the grass) fell. A block that pops off instead (a torch) is simply gone.
const GRID = { x: 0, y: -55, ground: -60, z: 0, spacing: 3, width: 40, settleTicks: 60 };
const LIQUIDS = new Set(["minecraft:water", "minecraft:flowing_water", "minecraft:lava", "minecraft:flowing_lava"]);

// The tools whose drops are sampled for every block: bare hand, the best tool of each kind, shears, and every pickaxe tier
// (the minimum tier of an ore is where its drop appears).
const TOOLS = [
  "minecraft:netherite_pickaxe", "minecraft:netherite_axe", "minecraft:netherite_shovel", "minecraft:netherite_hoe",
  "minecraft:netherite_sword", "minecraft:shears",
  "minecraft:wooden_pickaxe", "minecraft:stone_pickaxe", "minecraft:copper_pickaxe", "minecraft:iron_pickaxe",
  "minecraft:golden_pickaxe", "minecraft:diamond_pickaxe",
];

// Every enchantment BDS registers; read once, for the enchantment rows and for what each enchantable item accepts.
let ENCHANTMENTS = [];

function liquidFacts(permutation) {
  // How a block meets water: whether it can hold it (waterlogging), whether flowing water breaks it, whether it stops the flow, and
  // whether flowing into it spawns the block's drops.
  const facts = {};
  for (const [key, method] of [["can_contain", "canContainLiquid"], ["destroyed_by_spread", "canBeDestroyedByLiquidSpread"],
                               ["blocking", "isLiquidBlocking"], ["spread_causes_spawn", "liquidSpreadCausesSpawn"]]) {
    try { facts[key] = permutation[method](mc.LiquidType.Water); } catch (e) { facts[key] = "error: " + String(e); }
  }
  return facts;
}

function item(type) {
  let stack;
  try { stack = new mc.ItemStack(type.id); } catch (e) { return { name: type.id, error: String(e) }; }
  const durability = stack.getComponent("minecraft:durability");
  const food = stack.getComponent("minecraft:food");
  const enchantable = stack.getComponent("minecraft:enchantable");
  return {
    name: type.id,
    tags: stack.getTags().sort(),
    max_stack: stack.maxAmount,
    max_durability: durability ? durability.maxDurability : null,
    food: food ? { nutrition: food.nutrition, saturation_modifier: food.saturationModifier, can_always_eat: food.canAlwaysEat, converts_to: food.usingConvertsTo || null } : null,
    enchant_slots: enchantable ? [...enchantable.slots].map(String).sort() : null,
    enchantments: enchantable ? ENCHANTMENTS.filter(e => {
      try { return enchantable.canAddEnchantment({ type: e, level: 1 }); } catch { return false; }
    }).map(e => e.id).sort() : null,
  };
}

function drops(loot, permutation, tool, samples = LOOT_SAMPLES) {
  const seen = new Map();
  let hits = 0;
  for (let i = 0; i < samples; i++) {
    const stacks = loot.generateLootFromBlockPermutation(permutation, tool ? new mc.ItemStack(tool) : undefined) ?? [];
    if (stacks.length > 0) hits++;
    for (const s of stacks) seen.set(s.typeId, Math.max(seen.get(s.typeId) ?? 0, s.amount));
  }
  return { hits, items: Object.fromEntries([...seen.entries()].sort()) };
}

function block(type, loot) {
  let permutation;
  try { permutation = mc.BlockPermutation.resolve(type.id); } catch (e) { return { name: type.id, error: String(e) }; }
  const result = { name: type.id, tags: permutation.getTags().sort(), water: liquidFacts(permutation), drops: {} };
  try { result.drops.hand = drops(loot, permutation, null, HAND_SAMPLES); } catch (e) { result.drops.hand = { error: String(e) }; }
  for (const tool of TOOLS) {
    try { result.drops[tool] = drops(loot, permutation, tool); } catch (e) { result.drops[tool] = { error: String(e) }; }
  }
  return result;
}

function probeGravity(blocks) {
  const dim = mc.world.getDimension("overworld");
  const span = GRID.spacing * GRID.width;
  // An area left by an earlier run keeps its old bounds: remove it first (the command fails when there is none).
  try { dim.runCommand("tickingarea remove zenith_gravity"); } catch { }
  dim.runCommand(`tickingarea add ${GRID.x} ${GRID.y} ${GRID.z} ${GRID.x + span} ${GRID.y} ${GRID.z + span} zenith_gravity`);
  // A ticking area loads over the next ticks; place once every chunk of the grid takes a write (a chunk can answer reads before it
  // ticks, and only a ticking chunk takes a write). The probe write is air, where the grid's columns are cleared anyway.
  const loaded = () => {
    for (let x = GRID.x; x <= GRID.x + span; x += 16)
      for (let z = GRID.z; z <= GRID.z + span; z += 16)
        try { dim.setBlockType({ x, y: GRID.y, z }, "minecraft:air"); } catch { return false; }
    return true;
  };
  let waited = 0;
  const wait = mc.system.runInterval(() => {
    if (!loaded()) {
      if (++waited > 60) { mc.system.clearRun(wait); emit("error", "the gravity grid's ticking area never loaded"); }
      return;
    }
    mc.system.clearRun(wait);
    place();
  }, 20);

  function place() {
    const placed = new Map();
    // Liquids flow into the neighbouring columns (water turns concrete powder into concrete); they do not fall, so they are not placed.
    const candidates = blocks.filter(type => !LIQUIDS.has(type.id));
    candidates.forEach((type, i) => {
      const x = GRID.x + (i % GRID.width) * GRID.spacing, z = GRID.z + Math.floor(i / GRID.width) * GRID.spacing;
      try {
        // Clear the column first: a block left there by an earlier run would read as landed.
        for (let y = GRID.ground; y <= GRID.y; y++) dim.setBlockType({ x, y, z }, "minecraft:air");
        dim.setBlockType({ x, y: GRID.y, z }, type.id);
        placed.set(`${x},${z}`, type.id);
      } catch (e) { emit("gravity_error", { name: type.id, error: String(e) }); }
    });
    // A falling block is seen as a falling_block entity over its column while it falls, then as the same block on the ground.
    const falling = new Set();
    const watch = mc.system.runInterval(() => {
      for (const e of dim.getEntities({ type: "minecraft:falling_block" })) {
        const key = `${Math.floor(e.location.x)},${Math.floor(e.location.z)}`;
        if (placed.has(key)) falling.add(placed.get(key));
      }
    }, 1);
    mc.system.runTimeout(() => {
      mc.system.clearRun(watch);
      for (const [key, id] of placed) {
        const [x, z] = key.split(",").map(Number);
        if (dim.getBlock({ x, y: GRID.ground, z })?.typeId === id && dim.getBlock({ x, y: GRID.y, z })?.typeId !== id) falling.add(id);
      }
      emit("gravity", { placed: placed.size, falling: [...falling].sort() });
      emit("end", { blocks: blocks.length, loot_samples: LOOT_SAMPLES, hand_samples: HAND_SAMPLES, tools: TOOLS });
    }, GRID.settleTicks);
  }
}

// One block per step of a job: rolling loot ~500 times per block would otherwise hold a tick past the script watchdog (10 s).
function* dump() {
  try {
    const loot = mc.world.getLootTableManager();
    ENCHANTMENTS = mc.EnchantmentTypes.getAll();
    for (const e of ENCHANTMENTS) emit("enchantment", { name: e.id, max_level: e.maxLevel });
    const items = mc.ItemTypes.getAll();
    for (const type of items) emit("item", item(type));
    yield;
    const blocks = mc.BlockTypes.getAll();
    for (const type of blocks) {
      try { emit("block", block(type, loot)); } catch (e) { emit("block", { name: type.id, error: String(e) }); }
      yield;
    }
    emit("counts", { items: items.length, blocks: blocks.length, enchantments: ENCHANTMENTS.length });
    probeGravity(blocks);
  } catch (e) {
    emit("error", String(e) + " " + e.stack);
  }
}

mc.system.runTimeout(() => mc.system.runJob(dump()), 40);
