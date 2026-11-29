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
    private static (GameLoop Loop, WorldModule World, ServerServices Services) Compose()
    {
        var fx = new IntentTestFixture();
        var diagnostics = new ServerRuntimeDiagnostics();
        var loop = new GameLoop(fx.Clock, fx.Players, fx.Context.Logger);
        var services = new ServerServices(
            loop, diagnostics, fx.Players, fx.World, fx.Context.ItemPalette, fx.Context.Recipes, fx.Context.Durability,
            fx.Context.Creative, new EntityRuntime(), new PlayerSpatialIndex(),
            new MobSpawner(), fx.Context.Gate, fx.Context.EventBus, fx.Context.BlockPolicies, fx.Context.ContainerPolicies, fx.Context.EnvironmentPolicies, ChunkResidencySweepIntervalTicks: 200,
            fx.Context.Brewing, MovementAllowancePolicy.Disabled);
        return (loop, GameplayComposition.Register(services), services);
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
            typeof(DepartureSystem), typeof(PeerRelaySystem), typeof(TimeSyncSystem), typeof(MovementSystem), typeof(PlayerSpatialIndexSystem), typeof(HeldActionSystem), typeof(PlayerMeleeSystem), typeof(ChatSystem), typeof(GameModeSystem),
            // entities
            typeof(KnockbackSystem), typeof(ZombieSystem), typeof(MinecartSystem), typeof(ProjectileSystem), typeof(SkeletonSystem), typeof(CowSystem), typeof(CreeperSystem),
            typeof(EndermanSystem), typeof(BatSystem), typeof(SpiderSystem), typeof(VillagerSystem), typeof(GolemSystem), typeof(FishSystem), typeof(MobHazardSystem), typeof(MobEffectSystem),
            typeof(TransientActorSystem), typeof(LightningSystem), typeof(EntityCommandSystem),
            typeof(DeathAnimationSystem), typeof(MobSpawner), typeof(NaturalSpawnSystem),
            // world
            typeof(WorldStateSyncSystem), typeof(WeatherSystem), typeof(BlockDigSystem), typeof(BlockEditSystem), typeof(BucketSystem), typeof(ItemUseSystem), typeof(GravitySystem), typeof(BlockUpdateSystem), typeof(RandomTickSystem), typeof(FloorDropSystem), typeof(ExperienceOrbSystem),
            typeof(InventorySystem), typeof(BrewingStandSystem), typeof(HungerSystem), typeof(AirSupplySystem), typeof(BurnSystem), typeof(FreezeSystem), typeof(EffectSystem), typeof(EquipmentSystem), typeof(ChunkStreamSystem), typeof(ChunkResidencySystem), typeof(PresenceSystem)
        ];
        Assert.Equal(expected, loop.Systems.Select(system => system.GetType()).ToArray());
    }

    [Fact]
    public void Every_registered_system_is_named_by_its_class_and_the_diagnostics_layout_has_exactly_those_names()
    {
        var (loop, _, services) = Compose();

        var registered = loop.Systems.Select(system => GameSystemAttribute.NameOf(system.GetType())).ToArray();
        Assert.All(registered, name => Assert.NotNull(name));
        Assert.Equal(registered.Length, registered.Distinct().Count());
        Assert.Equal(registered.OrderBy(n => n, StringComparer.Ordinal), services.Diagnostics.Systems.Keys.OrderBy(n => n, StringComparer.Ordinal));
    }

    [Fact]
    public void The_world_module_hands_back_the_gravity_system_shutdown_needs()
    {
        var (loop, world, _) = Compose();
        Assert.Contains(world.Gravity, loop.Systems);
    }

    [Fact]
    public void Every_summonable_species_is_registered_by_the_entity_module()
    {
        var (_, _, services) = Compose();
        var names = services.Spawner.Names;
        Assert.Throws<InvalidOperationException>(() => services.Spawner.Register("late-species", (_, _, _) => { }));
        Assert.Equal(
            new[] { "bat", "cow", "creeper", "enderman", "fish", "iron_golem", "minecart", "skeleton", "spider", "villager", "zombie" },
            names);
    }
}
