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
        var husk = new HuskSystem(world, players, entities, palette, paths: paths);
        var stray = new StraySystem(world, players, entities, projectile, palette, paths: paths);
        var bat = new BatSystem(world, players, entities, palette);
        var villager = new VillagerSystem(world, players, entities, palette);

        creeper.Explosion.Mobs = damage;


        // Pushes move actors before any species ticks, so a push is replicated by that species' move batch.
        s.Register(new KnockbackSystem(world, entities));
        // One line per species (ADR §193, §232), in tick order: its sensor events are checked, its damage entry, tick, registry entry,
        // selector name and /summon spawn with its live count are registered.
        var species = new SpeciesRegistry();
        var directory = new MobDirectory();
        var spawner = s.Spawner;
        Add(zombie);
        Add(minecart);
        s.Register(projectile);
        Add(skeleton);
        Add(cow);
        Add(creeper);
        Add(enderman);
        Add(bat);
        Add(spider);
        Add(villager);
        Add(golem);
        Add(fish);
        Add(husk);
        Add(stray);
        // What the world does to every living body, players and mobs alike (ADR §191); which mobs are aquatic or undead and what each
        // breathes the registry answers from the species' pack data (ADR §220, §232).
        // Unscoped: it judges every player against its own dimension, and the mobs against theirs (ADR §301).
        s.RegisterUnscoped(new HazardSystem(bodies, world, palette, species));
        var transients = new TransientActorSystem(players, entities, bodies);
        s.Register(transients);
        s.Register(new LightningSystem(world, players, entities, damage, bodies, transients, s.EnvironmentPolicies));

        // Commands that act on selected entities queue on the spawner's queue and run here, on the loop, where the entities live.
        s.Register(new EntityCommandSystem(entities, players, damage, bodies, directory, s.Spawner.Targeted, s.Gate));
        s.Register(new DeathAnimationSystem(entities));

        s.Register(spawner);
        var spawnTable = SpawnTable.Default;
        spawner.Freeze(spawnTable);
        s.Register(new NaturalSpawnSystem(world, spawner, spawnTable));

        return new EntityModuleOutputs(projectile, transients, bodies);

        void Add(ISpecies one)
        {
            SpeciesChecks.CheckSensors(one.Definition, one.HandledEvents);
            damage.Register(one);
            s.Register(one);
            species.Add(one);
            directory.Register(one.Definition.Id, one.Owns);
            // A new mob is a baby by its species' pack spawn chance, for /summon and natural spawning alike (ADR §233).
            spawner.Register(one.Definition.Id, (x, y, z) => one.Spawn(x, y, z, species.RollsBaby(one)), () => one.Count);
        }
    }
}
