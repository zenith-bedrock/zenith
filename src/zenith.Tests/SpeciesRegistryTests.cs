using Xunit;
using Zenith.Ecs;
using Zenith.Gameplay.Entities;
using Zenith.Gameplay.Runtime;
using Zenith.Gameplay.Survival;
using Zenith.World;

namespace Zenith.Tests;

/// <summary>
/// ADR §232: every species is registered once, under its <c>mobs.json</c> id, in a registry that answers by capability from the species'
/// pack data; the hazards ask it, and <c>/summon</c> reaches every species by its id.
/// </summary>
public sealed class SpeciesRegistryTests
{
    [Fact]
    public void Every_species_is_registered_under_its_rows_id()
    {
        var ids = MobDefinitions.All.Select(d => d.Id).Order(StringComparer.Ordinal).ToArray();

        // The names /summon has always used; GameplayCompositionTests checks the entity module registers exactly these for /summon.
        Assert.Equal(ids.Length, ids.Distinct().Count());
        Assert.Equal(["bat", "cow", "creeper", "enderman", "fish", "iron_golem", "minecart", "skeleton", "spider", "villager", "zombie"], ids);
        Assert.Equal("iron_golem", MobDefinitions.Golem.Id);
    }

    [Fact]
    public void Capabilities_come_from_the_species_pack_data()
    {
        var fx = new IntentTestFixture();
        var stores = new EntityRuntime();
        var zombies = new ZombieSystem(fx.World, fx.Players, stores, fx.Context.ItemPalette);
        var fish = new FishSystem(fx.World, fx.Players, stores, fx.Context.ItemPalette);
        var golems = new GolemSystem(fx.World, fx.Players, stores, fx.Context.ItemPalette);
        var projectiles = new ProjectileSystem(fx.World, fx.Players, stores, new DamageDispatch(), new PlayerSpatialIndex());
        var skeletons = new SkeletonSystem(fx.World, fx.Players, stores, projectiles, fx.Context.ItemPalette);
        var registry = SpeciesRegistry.Of(zombies, fish, golems, skeletons);

        var zombie = zombies.SpawnZombie(0.5f, Blocks.FlatSpawnY, 0.5f);
        var cod = fish.SpawnFish(2.5f, Blocks.FlatSpawnY, 0.5f);
        var golem = golems.SpawnGolem(4.5f, Blocks.FlatSpawnY, 0.5f);
        var skeleton = skeletons.SpawnSkeleton(6.5f, Blocks.FlatSpawnY, 0.5f);

        // type_family undead: the zombie and the skeleton; aquatic: the fish.
        Assert.True(registry.IsUndead(zombie) && registry.IsUndead(skeleton));
        Assert.False(registry.IsUndead(golem) || registry.IsUndead(cod));
        Assert.True(registry.IsAquatic(cod));
        Assert.False(registry.IsAquatic(zombie));
        // behavior.ranged_attack: the skeleton only.
        Assert.True(registry.IsRanged(skeleton));
        Assert.False(registry.IsRanged(zombie));
        // minecraft:breathable: the zombie breathes water too; the golem has none and does not breathe.
        Assert.Equal(MobDefinitions.Zombie.Breath, registry.BreathOf(zombie));
        Assert.Null(registry.BreathOf(golem));
        Assert.Same(golems, registry.SpeciesOf(golem));
        Assert.Same(skeletons, registry.Find("skeleton"));
        Assert.Null(registry.SpeciesOf(new EntityId(12345, 1)));
    }

    [Fact]
    public void Two_species_with_one_id_fail_composition()
    {
        var fx = new IntentTestFixture();
        var stores = new EntityRuntime();
        var first = new ZombieSystem(fx.World, fx.Players, stores, fx.Context.ItemPalette);
        var second = new ZombieSystem(fx.World, fx.Players, stores, fx.Context.ItemPalette);

        Assert.Throws<InvalidOperationException>(() => SpeciesRegistry.Of(first, second));
    }

    [Fact]
    public async Task A_species_burns_in_daylight_by_its_families_alone()
    {
        var fx = new IntentTestFixture();
        await fx.World.GetOrCreateColumnAsync(0, 0);
        for (var x = 0; x < 16; x++)
            for (var z = 0; z < 16; z++)
            {
                fx.World.SetBlock(x, 199, z, Blocks.Stone);
                for (var y = 200; y < 212; y++) fx.World.SetBlock(x, y, z, Blocks.Air);
            }

        var stores = new EntityRuntime();
        var cows = new CowSystem(fx.World, fx.Players, stores, fx.Context.ItemPalette, new Random(1));
        var damage = new DamageDispatch();
        damage.Register(cows);
        var cow = cows.SpawnCow(8.5f, 200f, 8.5f);
        // The same cow system, registered as a species whose pack families include undead: nothing else marks it as one.
        var undeadCow = MobDefinitions.Cow with { Families = new HashSet<string>(StringComparer.Ordinal) { "undead", "mob" }, Id = "undead_cow" };
        var hazard = new HazardSystem(new LivingBodies(fx.Players, stores, damage), fx.World, fx.Context.ItemPalette,
            SpeciesRegistry.Of(new AsSpecies(cows, undeadCow)));
        fx.Clock.AdvanceBy(2000);

        for (var i = 0; i < 20; i++)
        {
            fx.Clock.AdvanceBy(1);
            hazard.Tick(fx.Clock, fx.Players.Online);
        }

        Assert.True(hazard.BurnTicksOf(cow) > 0);
    }

    /// <summary>A species system registered under another definition.</summary>
    private sealed class AsSpecies(ISpecies inner, MobDefinition definition) : ISpecies
    {
        public MobDefinition Definition => definition;
        public IReadOnlySet<string> HandledEvents => inner.HandledEvents;
        public int Count => inner.Count;
        public bool Owns(EntityId id) => inner.Owns(id);
        public EntityId Spawn(float x, float y, float z, bool baby = false) => inner.Spawn(x, y, z, baby);
        public void Tick(GameClock clock, IReadOnlyList<Player.Player> online) => inner.Tick(clock, online);

        public bool TryApplyDamage(EntityId id, DamageSource source, float amount, IReadOnlyList<Player.Player> online, ulong currentTick) =>
            inner.TryApplyDamage(id, source, amount, online, currentTick);
    }
}
