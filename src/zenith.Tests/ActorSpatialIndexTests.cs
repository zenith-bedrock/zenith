using Xunit;
using Zenith.Ecs;
using Zenith.Gameplay.Entities;
using Zenith.World;

namespace Zenith.Tests;

/// <summary>ADR §193: one index of living mobs, built once per tick, answers "which mobs are near" for every area effect; none scans them all.</summary>
public sealed class ActorSpatialIndexTests
{
    private static (EntityRuntime Stores, List<EntityId> Mobs) Spread()
    {
        var fx = new IntentTestFixture();
        var stores = new EntityRuntime();
        var zombies = new ZombieSystem(fx.World, fx.Players, stores, fx.Context.ItemPalette);
        var mobs = new List<EntityId>();
        var random = new Random(5);
        for (var i = 0; i < 60; i++)
            mobs.Add(zombies.SpawnZombie(random.NextSingle() * 96f - 48f, 200f, random.NextSingle() * 96f - 48f));
        return (stores, mobs);
    }

    [Fact]
    public void The_index_finds_exactly_the_mobs_a_full_scan_finds()
    {
        var (stores, _) = Spread();
        var random = new Random(9);
        for (var q = 0; q < 50; q++)
        {
            var (x, z, r) = (random.NextSingle() * 100f - 50f, random.NextSingle() * 100f - 50f, 1f + random.NextSingle() * 12f);
            bool Within(EntityId id) => stores.Positions.TryGet(id, out var p) && MathF.Abs(p.X - x) <= r && MathF.Abs(p.Z - z) <= r;

            var scanned = new HashSet<EntityId>();
            foreach (var id in Query.With(stores.Health, stores.Positions))
                if (Within(id)) scanned.Add(id);
            var indexed = new HashSet<EntityId>();
            foreach (var id in stores.Actors.Near(x, z, r, tick: 1))
                if (Within(id)) indexed.Add(id);
            Assert.Equal(scanned, indexed);
        }
    }

    [Fact]
    public void It_is_built_once_per_tick_and_again_on_the_next()
    {
        var (stores, mobs) = Spread();
        var moved = mobs[0];
        Assert.True(stores.Positions.TryGet(moved, out var start));
        Assert.Contains(moved, Collect(stores, start.X, start.Z, 0.5f, tick: 7));

        ref var pos = ref stores.Positions.GetRef(moved);
        (pos.X, pos.Z) = (500f, 500f);
        Assert.DoesNotContain(moved, Collect(stores, 500f, 500f, 0.5f, tick: 7));   // the same tick shares its snapshot
        Assert.Contains(moved, Collect(stores, 500f, 500f, 0.5f, tick: 8));         // the next tick sees the move
    }

    private static List<EntityId> Collect(EntityRuntime stores, float x, float z, float r, ulong tick)
    {
        var found = new List<EntityId>();
        foreach (var id in stores.Actors.Near(x, z, r, tick)) found.Add(id);
        return found;
    }

    [Fact]
    public void No_area_effect_scans_every_mob()
    {
        var root = SourceRoot();
        foreach (var file in new[]
                 {
                     "Gameplay/Entities/ProjectileSystem.cs", "Gameplay/Entities/LightningSystem.cs", "Gameplay/Entities/ProjectileConfig.cs",
                     "Gameplay/Entities/TransientActorSystem.cs", "Gameplay/WorldInteraction/Explosion.cs",
                 })
        {
            var text = File.ReadAllText(Path.Combine(root, file));
            Assert.DoesNotContain("Query.With(stores.Health, stores.Positions)", text);
            Assert.DoesNotContain("Query.With(_stores.Health, _stores.Positions)", text);
        }
    }

    private static string SourceRoot([System.Runtime.CompilerServices.CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", "zenith"));
}
