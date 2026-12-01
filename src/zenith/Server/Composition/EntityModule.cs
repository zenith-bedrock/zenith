using Zenith.Gameplay.Survival;
using Zenith.Gameplay.Entities;

namespace Zenith.Server.Composition;

/// <summary>
/// Every mob species, projectiles, and the two ways mobs enter the world (<c>/summon</c> and natural spawning).
///
/// DamageDispatch is one shared mutable instance, threaded through every species and consulted at Tick time, not snapshotted at
/// construction, so <c>Register</c> calls only need to land before the loop starts ticking. SkeletonSystem is the one real
/// construction-order dependency: it takes the already-built ProjectileSystem (it fires arrows through it). The spawner is created by
/// the composition root (<see cref="ServerServices.Spawner"/>) so the command layer can be built from it without depending on this
/// module having run.
/// </summary>
static class EntityModule
{
    public const string Name = "entities";

    public static EntityModuleOutputs Register(ServerServices s)
    {
        var (world, players, entities, palette) = (s.World, s.Players, s.Entities, s.ItemPalette);
        var damage = new DamageDispatch(entities); // mob hits run the shared body stages from the mob bodies (ADR §191)
        var bodies = new LivingBodies(players, entities, damage);

        // One path finder for every walking species, so the per-tick search budget is the world's (ADR §231).
        var paths = new PathFinder(world);
        var zombie = new ZombieSystem(world, players, entities, palette, paths: paths);
        var minecart = new MinecartSystem(world, players, entities, palette);
        var cow = new CowSystem(world, players, entities, palette);
        var spider = new SpiderSystem(world, players, entities, palette, paths: paths);
        var fish = new FishSystem(world, players, entities, palette);
        var creeper = new CreeperSystem(world, players, entities, palette, s.EnvironmentPolicies, paths: paths);
        var enderman = new EndermanSystem(world, players, entities, palette);
        var golem = new GolemSystem(world, players, entities, palette, paths);
        var projectile = new ProjectileSystem(world, players, entities, damage, s.PlayerSpatial, bodies: bodies);
        var skeleton = new SkeletonSystem(world, players, entities, projectile, palette, paths: paths);
        var bat = new BatSystem(world, players, entities, palette);
        var villager = new VillagerSystem(world, players, entities, palette);

        creeper.Explosion.Mobs = damage;


        // Pushes move actors before any species ticks, so a push is replicated by that species' move batch.
        s.Register(new KnockbackSystem(world, entities));
        // One line per species (ADR §193): its sensor events are checked, its damage entry registered and its tick registered, in tick order.
        RegisterSpecies(zombie);
        RegisterSpecies(minecart);
        s.Register(projectile);
        RegisterSpecies(skeleton);
        RegisterSpecies(cow);
        RegisterSpecies(creeper);
        RegisterSpecies(enderman);
        RegisterSpecies(bat);
        RegisterSpecies(spider);
        RegisterSpecies(villager);
        RegisterSpecies(golem);
        RegisterSpecies(fish);
        // What the world does to every living body, players and mobs alike (ADR §191): fish are aquatic, zombies and skeletons undead.
        // What each mob breathes is its species' pack minecraft:breathable (ADR §220).
        ISpecies[] breathers = [zombie, minecart, skeleton, cow, creeper, enderman, bat, spider, villager, golem, fish];
        s.Register(new HazardSystem(bodies, world, palette, fish.Owns, id => zombie.Owns(id) || skeleton.Owns(id),
            breathOf: id => Array.Find(breathers, sp => sp.Owns(id))?.Definition.Breath));
        var transients = new TransientActorSystem(players, entities, bodies);
        s.Register(transients);
        s.Register(new LightningSystem(world, players, entities, damage, bodies, transients, s.EnvironmentPolicies));

        // What a selector's type= means: the species by the name /summon uses. Commands that act on selected entities queue on the spawner's
        // queue and run here, on the loop, where the entities live.
        var species = new MobDirectory();
        species.Register("zombie", zombie.Owns);
        species.Register("minecart", minecart.Owns);
        species.Register("cow", cow.Owns);
        species.Register("spider", spider.Owns);
        species.Register("fish", fish.Owns);
        species.Register("creeper", creeper.Owns);
        species.Register("enderman", enderman.Owns);
        species.Register("iron_golem", golem.Owns);
        species.Register("skeleton", skeleton.Owns);
        species.Register("bat", bat.Owns);
        species.Register("villager", villager.Owns);
        s.Register(new EntityCommandSystem(entities, players, damage, bodies, species, s.Spawner.Targeted, s.Gate));
        s.Register(new DeathAnimationSystem(entities));

        var spawner = s.Spawner;
        spawner.Register("zombie", (x, y, z) => zombie.SpawnZombie(x, y, z), () => zombie.Zombies.Count);
        spawner.Register("cow", (x, y, z) => cow.SpawnCow(x, y, z), () => cow.Cows.Count);
        spawner.Register("creeper", (x, y, z) => creeper.SpawnCreeper(x, y, z), () => creeper.Creepers.Count);
        spawner.Register("spider", (x, y, z) => spider.SpawnSpider(x, y, z), () => spider.Spiders.Count);
        spawner.Register("skeleton", (x, y, z) => skeleton.SpawnSkeleton(x, y, z), () => skeleton.Skeletons.Count);
        spawner.Register("iron_golem", (x, y, z) => golem.SpawnGolem(x, y, z));
        spawner.Register("enderman", (x, y, z) => enderman.SpawnEnderman(x, y, z), () => enderman.Endermen.Count);
        spawner.Register("fish", (x, y, z) => fish.SpawnFish(x, y, z));
        spawner.Register("minecart", (x, y, z) => minecart.SpawnMinecart(x, y, z));
        spawner.Register("bat", (x, y, z) => bat.SpawnBat(x, y, z), () => bat.Bats.Count);
        spawner.Register("villager", (x, y, z) => villager.SpawnVillager(x, y, z), () => villager.Villagers.Count);
        s.Register(spawner);
        var spawnTable = SpawnTable.Default;
        spawner.Freeze(spawnTable);
        s.Register(new NaturalSpawnSystem(world, spawner, spawnTable));

        return new EntityModuleOutputs(projectile, transients, bodies);

        void RegisterSpecies(ISpecies species)
        {
            SpeciesChecks.CheckSensors(species.Definition, species.HandledEvents);
            damage.Register(species);
            s.Register(species);
        }
    }
}
