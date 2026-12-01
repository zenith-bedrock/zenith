using Zenith.Ecs;
using Zenith.Gameplay.Entities;
using Zenith.Gameplay.Inventory;
using Zenith.Gameplay.Replication;
using Zenith.Gameplay.Runtime;
using Zenith.Gameplay.Survival;
using Zenith.Gameplay.WorldInteraction;
using Zenith.Gameplay.WorldInteraction.Fluids;
using Zenith.Server;
using Zenith.Server.Composition;
using Zenith.Session;
using Xunit;

namespace Zenith.Tests;

public sealed class GameplayCompositionTests
{
    private static IGameSystem Unwrap(IGameSystem system) => system is DimensionScopedSystem scoped ? scoped.Inner : system;

    /// <summary>The runtime the server composes (ADR §184), with every gameplay system registered as the server registers them.</summary>
    private static (GameLoop Loop, WorldModule World, ServerServices Services) Compose()
    {
        var fx = new IntentTestFixture();
        var world = fx.Runtime.RegisterGameplay();
        return (fx.Runtime.Loop, world, fx.Runtime.Services);
    }

    /// <summary>
    /// Everything modules share exists before any module runs (ADR §182): a member a module could set halfway through composition would
    /// make another module's behaviour depend on the order they ran in.
    /// </summary>
    [Fact]
    public void Server_services_have_no_settable_members()
    {
        var settable = typeof(ServerServices).GetProperties()
            .Where(p => p.SetMethod is { IsPublic: true } && !p.SetMethod.ReturnParameter.GetRequiredCustomModifiers()
                .Any(m => m.FullName == "System.Runtime.CompilerServices.IsExternalInit"))
            .Select(p => p.Name);
        Assert.Empty(settable);
    }

    /// <summary>
    /// The tick order is behaviour (registration order = execution order), so it is pinned here. Changing it should be a decision a reviewer
    /// sees in this list, not a side effect of moving a line.
    /// </summary>
    [Fact]
    public void Systems_run_in_the_documented_order()
    {
        var (loop, _, _) = Compose();

        Type[] expected =
        [
            // player input
            typeof(DepartureSystem), typeof(PeerRelaySystem), typeof(TimeSyncSystem), typeof(MovementSystem), typeof(PlayerSpatialIndexSystem), typeof(HeldActionSystem), typeof(PlayerMeleeSystem), typeof(ShieldSystem), typeof(ChatSystem), typeof(Zenith.Gameplay.Commands.CommandSystem), typeof(GameModeSystem),
            // entities
            typeof(KnockbackSystem), typeof(ZombieSystem), typeof(MinecartSystem), typeof(ProjectileSystem), typeof(SkeletonSystem), typeof(CowSystem), typeof(CreeperSystem),
            typeof(EndermanSystem), typeof(BatSystem), typeof(SpiderSystem), typeof(VillagerSystem), typeof(GolemSystem), typeof(FishSystem), typeof(HuskSystem), typeof(StraySystem), typeof(HazardSystem),
            typeof(TransientActorSystem), typeof(LightningSystem), typeof(EntityCommandSystem),
            typeof(DeathAnimationSystem), typeof(MobSpawner), typeof(NaturalSpawnSystem),
            // world
            typeof(WorldStateSyncSystem), typeof(WeatherSystem), typeof(BlockDigSystem), typeof(BlockEditSystem), typeof(BucketSystem), typeof(ItemUseSystem), typeof(RangedWeaponSystem), typeof(GravitySystem), typeof(BlockUpdateSystem), typeof(Zenith.Gameplay.WorldInteraction.Redstone.RedstoneSystem), typeof(RandomTickSystem), typeof(FloorDropSystem), typeof(ExperienceOrbSystem),
            typeof(InventorySystem), typeof(BrewingStandSystem), typeof(FurnaceSystem), typeof(CampfireSystem), typeof(HungerSystem), typeof(EffectSystem), typeof(EquipmentSystem), typeof(JoinSystem), typeof(Zenith.Gameplay.WorldInteraction.Portals.PortalSystem), typeof(ChunkStreamSystem), typeof(ChunkResidencySystem), typeof(PresenceSystem)
        ];
        // A system scoped to a dimension (ADR §301) is listed as the system it runs.
        Assert.Equal(expected, loop.Systems.Select(system => Unwrap(system).GetType()).ToArray());
    }

    [Fact]
    public void Every_registered_system_is_named_by_its_class_and_the_diagnostics_layout_has_exactly_those_names()
    {
        var (loop, _, services) = Compose();

        var registered = loop.Systems.Select(system => GameSystemAttribute.NameOf(Unwrap(system).GetType())).ToArray();
        Assert.All(registered, name => Assert.NotNull(name));
        Assert.Equal(registered.Length, registered.Distinct().Count());
        Assert.Equal(registered.OrderBy(n => n, StringComparer.Ordinal), services.Diagnostics.Systems.Keys.OrderBy(n => n, StringComparer.Ordinal));
    }

    [Fact]
    public void The_world_module_hands_back_the_gravity_system_shutdown_needs()
    {
        var (loop, world, _) = Compose();
        Assert.Equal(world.Gravities, loop.Systems.Select(Unwrap).OfType<GravitySystem>());
    }

    [Fact]
    public void Every_summonable_species_is_registered_by_the_entity_module()
    {
        var (_, _, services) = Compose();
        var names = services.Spawner.Names;
        Assert.Throws<InvalidOperationException>(() => services.Spawner.Register("late-species", (_, _, _) => { }));
        Assert.Equal(
            new[] { "bat", "cow", "creeper", "enderman", "fish", "husk", "iron_golem", "minecart", "skeleton", "spider", "stray", "villager", "zombie" },
            names);
    }
}
