using Zenith.Ecs;
using Zenith.Player;
using Xunit;
using Zenith.Gameplay.Entities;
using Zenith.Gameplay.Survival;

namespace Zenith.Tests;

/// <summary>
/// Phase XXI — Projectile is the third ECS-authoritative actor, deliberately chosen to prove the
/// ECS isn't built around damageable actors: it has Position/Velocity/ActorIdentity
/// but no HealthComponent at all. Hit resolution against Zombie now goes through the generalized
/// cross-species query (<see cref="ProjectileSystem.Projectiles"/> vs. any entity with
/// Health+Position) rather than a direct <c>ZombieStore</c> coupling — see
/// docs/history/phases/phase-xxi-ecs-foundation-findings.md.
/// </summary>
public sealed class ProjectileSystemTests
{
    [Fact]
    public void ProjectileSpawnIsTickOwnedAndCarriesItsOwnerIdentity()
    {
        var fx = new IntentTestFixture();
        var owner = fx.AddInGamePlayer("owner");
        owner.Yaw = -90f; // +X
        var system = CreateSystem(fx, out _, out _, out var spatial);

        Shoot(system, fx, owner);
        Tick(system, spatial, fx);

        var id = Assert.Single(system.Projectiles);
        Assert.True(system.ProjectileStates.TryGet(id, out var state));
        Assert.Equal(owner.RuntimeId, state.OwnerRuntimeId);
        Assert.True(system.Stores.Positions.TryGet(id, out var pos));
        Assert.True(pos.X > owner.PositionX);
    }

    [Fact]
    public void ProjectileImpactDamagesZombieWithProjectileAttributionAndRemovesOnce()
    {
        var fx = new IntentTestFixture();
        var owner = fx.AddInGamePlayer("owner");
        owner.Yaw = -90f;
        var system = CreateSystem(fx, out var zombies, out _, out var spatial);
        var zombieId = zombies.SpawnZombie(1f, owner.PositionY, owner.PositionZ);
        zombies.TryApplyDamage(zombieId, DamageSource.Generic, 19f, fx.Players.Online, fx.Clock.CurrentTick);
        fx.Clock.AdvanceBy(11); // past the hit-invulnerability window — the arrow is a distinct, later hit.

        Shoot(system, fx, owner);
        Tick(system, spatial, fx);

        Assert.Empty(system.Projectiles);
        Assert.False(zombies.Stores.Entities.IsAlive(zombieId));

        Tick(system, spatial, fx);
        Assert.Empty(system.Projectiles);
    }

    [Theory]
    [InlineData(-0.1f, 1f)] // ceil(0.1 × 2)
    [InlineData(-1.6f, 4f)] // a mob arrow at launch speed: ceil(1.6 × 2)
    [InlineData(-1.2f, 3f)] // slowed by drag and range
    public void An_arrows_damage_is_its_speed_times_the_packs_power_multiplier_rounded_up(float velocityX, float expected)
    {
        var fx = new IntentTestFixture();
        var target = fx.AddInGamePlayer("target");
        var system = CreateSystem(fx, out _, out _, out var spatial);
        system.TrySpawnFromActor(999, -velocityX * 0.5f, target.PositionY + 1f, target.PositionZ, velocityX, 0f, 0f, fx.Players.Online);

        Tick(system, spatial, fx);

        Assert.Equal(expected, 20f - target.Health);
    }

    [Fact]
    public void A_critical_arrow_adds_up_to_half_its_damage_plus_one()
    {
        var impact = ProjectileConfig.PlayerArrow.ImpactDamage!.Value;
        var random = new Random(3);
        var plain = Enumerable.Range(0, 300).Select(_ => impact.Damage(3f, critical: false, random)).Distinct().ToArray();
        var critical = Enumerable.Range(0, 300).Select(_ => impact.Damage(3f, critical: true, random)).Distinct().Order().ToArray();

        Assert.Equal([6], plain);
        Assert.Equal([6, 7, 8, 9, 10], critical); // 6 + 0..(6 / 2 + 1)
    }

    [Fact]
    public void ActorProjectileImpactDamagesAnotherPlayerAndRemovesOnce()
    {
        var fx = new IntentTestFixture();
        var target = fx.AddInGamePlayer("target");
        var system = CreateSystem(fx, out _, out _, out var spatial);
        system.TrySpawnFromActor(999, 0.4f, target.PositionY + 1f, target.PositionZ, -0.1f, 0f, 0f, fx.Players.Online);

        Tick(system, spatial, fx);

        Assert.Empty(system.Projectiles);
        Assert.Equal(19f, target.Health); // ceil(0.1 blocks a tick × 2)
    }

    /// <summary>Phase XXVIII characterization — the chunk-based candidate index must still find a hit whose actor sits in the neighboring chunk, not only the chunk containing the projectile's own position.</summary>
    [Fact]
    public void Projectile_hits_a_damageable_actor_just_across_a_chunk_boundary()
    {
        var fx = new IntentTestFixture();
        var owner = fx.AddInGamePlayer("owner");
        owner.PositionY = 100f;
        var system = CreateSystem(fx, out var zombies, out _, out var spatial);
        var zombieId = zombies.SpawnZombie(16.1f, 100f, 0f); // chunk (1, 0)

        // Explicit spawn one step from the target so the very first Advance() lands inside HitRadius,
        // straddling the chunk boundary at x=16 (chunk (0,0) -> chunk (1,0)).
        SpawnRaw(system, fx, owner.RuntimeId, 15.7f, 100f, 0f, 0.4f, 0f, 0f);

        Tick(system, spatial, fx);

        Assert.True(zombies.Stores.Health.TryGet(zombieId, out var health));
        Assert.True(health.State.Current < health.State.Maximum);
    }

    /// <summary>Phase XXVIII characterization — an actor well outside HitRadius of every position the projectile occupies this tick must never be hit, chunk membership notwithstanding.</summary>
    [Fact]
    public void Projectile_ignores_a_damageable_actor_far_outside_hit_radius()
    {
        var fx = new IntentTestFixture();
        var owner = fx.AddInGamePlayer("owner");
        owner.PositionY = 100f;
        var system = CreateSystem(fx, out var zombies, out _, out var spatial);
        var zombieId = zombies.SpawnZombie(500f, 100f, 500f);

        SpawnRaw(system, fx, owner.RuntimeId, 0f, 100f, 0f, 0.1f, 0f, 0f);
        Tick(system, spatial, fx);

        Assert.True(zombies.Stores.Health.TryGet(zombieId, out var health));
        Assert.Equal(health.State.Maximum, health.State.Current);
        Assert.Single(system.Projectiles); // still in flight, no hit consumed it
    }

    /// <summary>Phase XXVIII characterization — a mob-fired projectile can hit a player across the same chunk boundary the ECS-actor case above exercises.</summary>
    [Fact]
    public void Projectile_hits_a_player_just_across_a_chunk_boundary()
    {
        var fx = new IntentTestFixture();
        var target = fx.AddInGamePlayer("target");
        target.PositionX = 16.1f; // chunk (1, 0)
        var system = CreateSystem(fx, out _, out _, out var spatial);

        // ownerRuntimeId 999 is not any online player's RuntimeId, matching how a mob-fired arrow
        // is allowed to hit players (see FindHitPlayer's doc comment).
        SpawnRaw(system, fx, 999, 15.7f, target.PositionY + 1f, target.PositionZ, 0.4f, 0f, 0f);

        Tick(system, spatial, fx);

        Assert.True(target.Health < target.MaxHealth);
    }

    /// <summary>Phase XXIII-B regression, re-verified directly against the new candidate resolution: a projectile spawned at its own shooter's position must never damage that shooter.</summary>
    [Fact]
    public void Projectile_never_hits_its_own_shooter_actor()
    {
        var fx = new IntentTestFixture();
        var observer = fx.AddInGamePlayer("observer");
        var system = CreateSystem(fx, out var zombies, out _, out var spatial);
        var zombieId = zombies.SpawnZombie(10f, observer.PositionY, 0f);
        Assert.True(zombies.Stores.Identities.TryGet(zombieId, out var identity));

        SpawnRaw(system, fx, (long)identity.ActorRuntimeId, 10f, observer.PositionY, 0f, 0f, 0f, 0f);
        Tick(system, spatial, fx);

        Assert.True(zombies.Stores.Health.TryGet(zombieId, out var health));
        Assert.Equal(health.State.Maximum, health.State.Current);
    }

    [Fact]
    public void WorldImpactRemovesProjectileAndNeverMutatesZombieState()
    {
        var fx = new IntentTestFixture();
        var player = fx.AddInGamePlayer("observer");
        var system = CreateSystem(fx, out var zombies, out _, out var spatial);
        var zombieId = zombies.SpawnZombie(20f, player.PositionY, 0f);
        // A snowball is removed by the ground; an arrow sticks in it (ADR §402) and hurts nothing either.
        system.TrySpawn(ProjectileConfig.Snowball, player.RuntimeId, 0f, -60.5f, 0f, 0f, -0.1f, 0f, fx.Players.Online);
        system.TrySpawnFromActor(player.RuntimeId, 1f, -60.5f, 0f, 0f, -0.1f, 0f, fx.Players.Online);

        Tick(system, spatial, fx);

        var arrow = Assert.Single(system.Projectiles);
        Assert.True(system.ProjectileStates.TryGet(arrow, out var stuck));
        Assert.True(stuck.Stuck);
        Assert.True(zombies.Stores.Health.TryGet(zombieId, out var health));
        Assert.Equal(health.State.Maximum, health.State.Current);
    }

    [Fact]
    public void Projectile_skips_projection_when_authoritative_position_is_unchanged()
    {
        var fx = new IntentTestFixture();
        var observer = fx.AddInGamePlayer("observer");
        observer.Chunks.Radius = -1;
        var system = CreateSystem(fx, out _, out _, out var spatial);
        var id = SpawnRaw(system, fx, 999, 0.4f, -57f, 0f, 0f, 0f, 0f);

        Tick(system, spatial, fx);

        Assert.Equal(0, system.ReplicatedMoveCount);
        Assert.True(system.ReplicatedMoveSkippedCount > 0);
        Assert.True(system.Stores.Entities.IsAlive(id));
    }

    [Fact]
    public void LateJoinReceivesExistingProjectileState()
    {
        var fx = new IntentTestFixture();
        var first = fx.AddInGamePlayer("first");
        first.PositionY = 100f;
        first.Chunks.Radius = 1;
        first.Chunks.RememberMany([(0, 0)]);
        first.Yaw = -90f;
        var system = CreateSystem(fx, out _, out _, out var spatial);
        Shoot(system, fx, first);
        Tick(system, spatial, fx);
        Assert.Single(system.Projectiles);
        var before = fx.Transport.Captured.Count;

        var late = fx.AddInGamePlayer("late");
        late.Chunks.Radius = 1;
        late.Chunks.RememberMany([(0, 0)]);
        Tick(system, spatial, fx);
        foreach (var player in fx.Players.Online)
            player.Session.Transport.FlushOutgoing();

        Assert.True(fx.Transport.Captured.Count > before);
    }

    [Fact]
    public void Interest_reconciles_late_join_and_reconnect_without_stale_actor_state()
    {
        var fx = new IntentTestFixture();
        var first = fx.AddInGamePlayer("first");
        first.Chunks.Radius = -1;
        var system = CreateSystem(fx, out _, out _, out var spatial);
        var id = SpawnRaw(system, fx, first.RuntimeId, 0.5f, -57f, 0.5f, 0f, 0f, 0f);

        Tick(system, spatial, fx);
        var late = fx.AddInGamePlayer("late");
        late.Chunks.Radius = -1;
        Tick(system, spatial, fx);
        Assert.Equal(2, system.ReplicatedSpawnCount);

        late.IsInGame = false;
        Tick(system, spatial, fx);
        Assert.Equal(1, system.ReplicatedRemovalCount);

        late.IsInGame = true;
        Tick(system, spatial, fx);
        Assert.Equal(3, system.ReplicatedSpawnCount);
        Assert.True(system.Stores.Entities.IsAlive(id));
    }

    [Fact]
    public void ChunkInterest_reconcilesSpawnAndRemovalForRelevantObserversOnly()
    {
        var fx = new IntentTestFixture();
        var owner = fx.AddInGamePlayer("owner");
        var distant = fx.AddInGamePlayer("distant");
        owner.PositionY = distant.PositionY = 100f;
        owner.PositionZ = 0.5f;
        distant.PositionX = distant.PositionZ = 128f;
        owner.Chunks.Radius = distant.Chunks.Radius = 1;
        owner.Chunks.RememberMany([(0, 0)]);
        distant.Chunks.RememberMany([(8, 8)]);
        owner.Yaw = -90f;
        var system = CreateSystem(fx, out _, out _, out var spatial);

        Shoot(system, fx, owner);
        Tick(system, spatial, fx);
        Assert.Equal(1, system.ReplicatedSpawnCount);

        distant.Chunks.RememberMany([(0, 0)]);
        Assert.Single(system.Projectiles);
        Tick(system, spatial, fx);
        Assert.Single(system.Projectiles);
        Assert.Equal(2, system.ReplicatedSpawnCount);

        distant.Chunks.Forget(0, 0);
        Tick(system, spatial, fx);
        Assert.Equal(1, system.ReplicatedRemovalCount);
    }

    [Fact]
    public void ChunkInterest_reconcilesWhenProjectileCrossesIntoAnotherKnownColumn()
    {
        var fx = new IntentTestFixture();
        var west = fx.AddInGamePlayer("west");
        var east = fx.AddInGamePlayer("east");
        west.Chunks.Radius = east.Chunks.Radius = 1;
        west.Chunks.RememberMany([(0, 0)]);
        east.Chunks.RememberMany([(1, 0)]);
        var system = CreateSystem(fx, out _, out _, out var spatial);
        SpawnRaw(system, fx, west.RuntimeId, 15.8f, 100f, 0.5f, 0.5f, 0f, 0f);

        Tick(system, spatial, fx);

        Assert.Equal(2, system.ReplicatedSpawnCount);
        Assert.Equal(1, system.ReplicatedRemovalCount);
        Assert.Equal(0, system.ReplicatedMoveCount);
    }

    /// <summary>
    /// Spawns a projectile with an explicit position/velocity without going through the tick-owned
    /// `Shoot` helper — the old tests did this by constructing a <c>Projectile</c>
    /// object directly and adding it to a store; the ECS equivalent is calling the same
    /// <c>TrySpawnFromActor</c> the real spawn path uses, since there is no other way to attach a
    /// fully-formed entity outside gameplay's own composition step (by design — see
    /// docs/history/phases/phase-xxi-ecs-foundation-findings.md, "no dual authoritative state").
    /// </summary>
    /// <summary>An arrow from <paramref name="shooter"/>'s eyes along its yaw, as the removed attack-use path launched one (ADR §207).</summary>
    private static void Shoot(ProjectileSystem system, IntentTestFixture fx, Player.Player shooter)
    {
        var radians = shooter.Yaw * (MathF.PI / 180f);
        system.TrySpawnFromActor(shooter.RuntimeId, shooter.PositionX, shooter.PositionY + 1.2f, shooter.PositionZ,
            -MathF.Sin(radians) * 0.5f, 0.1f, MathF.Cos(radians) * 0.5f, fx.Players.Online);
    }

    private static EntityId SpawnRaw(ProjectileSystem system, IntentTestFixture fx, long ownerRuntimeId,
        float x, float y, float z, float vx, float vy, float vz)
    {
        system.TrySpawnFromActor(ownerRuntimeId, x, y, z, vx, vy, vz, fx.Players.Online);
        return system.Projectiles[^1];
    }

    /// <summary>
    /// Mirrors production ordering (<c>PlayerSpatialIndexSystem</c> rebuilds right after
    /// <c>MovementSystem</c>, before any mob/projectile system ticks) without needing the full
    /// GameLoop: rebuild this tick's player snapshot, then tick <paramref name="system"/>.
    /// </summary>
    private static void Tick(ProjectileSystem system, PlayerSpatialIndex spatial, IntentTestFixture fx)
    {
        spatial.Rebuild(fx.Players.Online);
        system.Tick(fx.Clock, fx.Players.Online);
    }

    private static ProjectileSystem CreateSystem(IntentTestFixture fx, out ZombieSystem zombies, out MinecartSystem minecarts) =>
        CreateSystem(fx, out zombies, out minecarts, out _);

    private static ProjectileSystem CreateSystem(IntentTestFixture fx, out ZombieSystem zombies, out MinecartSystem minecarts, out PlayerSpatialIndex spatial)
    {
        var stores = new EntityRuntime();
        zombies = new ZombieSystem(fx.World, fx.Players, stores, fx.Context.ItemPalette);
        minecarts = new MinecartSystem(fx.World, fx.Players, stores, fx.Context.ItemPalette);
        var damage = new DamageDispatch();
        damage.Register(zombies.Owns, zombies.TryApplyDamage);
        damage.Register(minecarts.Owns, minecarts.TryApplyDamage);
        spatial = new PlayerSpatialIndex();
        return new ProjectileSystem(fx.World, fx.Players, stores, damage, spatial);
    }

    /// <summary>
    /// Phase XXII — builds every ECS-damageable species (all five: Zombie/Minecart/Cow/Skeleton/
    /// Spider) registered into one shared <see cref="DamageDispatch"/>, for the damage-seam tests
    /// below proving Projectile no longer needs a per-species type-switch to hit any of them.
    /// </summary>
    private static ProjectileSystem CreateSystemWithFullRoster(
        IntentTestFixture fx, out ZombieSystem zombies, out MinecartSystem minecarts,
        out CowSystem cows, out SpiderSystem spiders)
    {
        var stores = new EntityRuntime();
        zombies = new ZombieSystem(fx.World, fx.Players, stores, fx.Context.ItemPalette);
        minecarts = new MinecartSystem(fx.World, fx.Players, stores, fx.Context.ItemPalette);
        cows = new CowSystem(fx.World, fx.Players, stores, fx.Context.ItemPalette);
        spiders = new SpiderSystem(fx.World, fx.Players, stores, fx.Context.ItemPalette);
        var damage = new DamageDispatch();
        damage.Register(zombies.Owns, zombies.TryApplyDamage);
        damage.Register(minecarts.Owns, minecarts.TryApplyDamage);
        damage.Register(cows.Owns, cows.TryApplyDamage);
        damage.Register(spiders.Owns, spiders.TryApplyDamage);
        return new ProjectileSystem(fx.World, fx.Players, stores, damage, new PlayerSpatialIndex());
    }

    [Fact]
    public void Projectile_can_damage_a_cow_through_the_shared_dispatch_not_a_species_switch()
    {
        var fx = new IntentTestFixture();
        var owner = fx.AddInGamePlayer("hunter");
        var system = CreateSystemWithFullRoster(fx, out _, out _, out var cows, out _);
        var cowId = cows.SpawnCow(10f, 100f, 0f); // 10 HP; a 6-damage hit must leave it alive but wounded, not untouched.
        Assert.True(cows.Stores.Health.TryGet(cowId, out var before));
        var maxHealth = before.State.Maximum;

        SpawnRaw(system, fx, owner.RuntimeId, 9.7f, 100f, 0f, 0.05f, 0f, 0f);
        system.Tick(fx.Clock, fx.Players.Online);

        Assert.True(cows.Stores.Health.TryGet(cowId, out var after));
        Assert.True(after.State.Current < maxHealth); // dispatch actually applied damage, not a silent no-op
        Assert.Empty(system.Projectiles);
    }

    [Fact]
    public void Projectile_can_damage_a_spider_through_the_shared_dispatch_not_a_species_switch()
    {
        var fx = new IntentTestFixture();
        var owner = fx.AddInGamePlayer("hunter");
        var system = CreateSystemWithFullRoster(fx, out _, out _, out _, out var spiders);
        var spiderId = spiders.SpawnSpider(10f, 100f, 0f); // 16 HP; a 6-damage hit must leave it alive but wounded, not untouched.
        Assert.True(spiders.Stores.Health.TryGet(spiderId, out var before));
        var maxHealth = before.State.Maximum;

        SpawnRaw(system, fx, owner.RuntimeId, 9.7f, 100f, 0f, 0.05f, 0f, 0f);
        system.Tick(fx.Clock, fx.Players.Online);

        Assert.True(spiders.Stores.Health.TryGet(spiderId, out var after));
        Assert.True(after.State.Current < maxHealth); // dispatch actually applied damage, not a silent no-op
        Assert.Empty(system.Projectiles);
    }

    [Fact]
    public void Projectile_can_damage_a_minecart_through_the_shared_dispatch_not_a_species_switch()
    {
        var fx = new IntentTestFixture();
        var owner = fx.AddInGamePlayer("hunter");
        var system = CreateSystemWithFullRoster(fx, out _, out var minecarts, out _, out _);
        var minecartId = minecarts.SpawnMinecart(10f, 100f, 0f);
        Assert.True(minecarts.Stores.Entities.IsAlive(minecartId));
        minecarts.TryApplyDamage(minecartId, DamageSource.Generic, 5f, fx.Players.Online, fx.Clock.CurrentTick); // one HP left: any arrow (at least 1) kills
        fx.Clock.AdvanceBy(11);

        SpawnRaw(system, fx, owner.RuntimeId, 9.7f, 100f, 0f, 0.05f, 0f, 0f);
        system.Tick(fx.Clock, fx.Players.Online);

        Assert.False(minecarts.Stores.Entities.IsAlive(minecartId)); // dispatch actually applied damage, not a silent no-op
        Assert.Empty(system.Projectiles);
    }

    [Fact]
    public void Projectile_can_damage_a_skeleton_through_the_shared_dispatch_not_a_species_switch()
    {
        var fx = new IntentTestFixture();
        var owner = fx.AddInGamePlayer("hunter");
        var stores = new EntityRuntime();
        var zombies = new ZombieSystem(fx.World, fx.Players, stores, fx.Context.ItemPalette);
        var minecarts = new MinecartSystem(fx.World, fx.Players, stores, fx.Context.ItemPalette);
        var cows = new CowSystem(fx.World, fx.Players, stores, fx.Context.ItemPalette);
        var spiders = new SpiderSystem(fx.World, fx.Players, stores, fx.Context.ItemPalette);
        var damage = new DamageDispatch();
        damage.Register(zombies.Owns, zombies.TryApplyDamage);
        damage.Register(minecarts.Owns, minecarts.TryApplyDamage);
        damage.Register(cows.Owns, cows.TryApplyDamage);
        damage.Register(spiders.Owns, spiders.TryApplyDamage);
        var system = new ProjectileSystem(fx.World, fx.Players, stores, damage, new PlayerSpatialIndex());
        var skeletons = new SkeletonSystem(fx.World, fx.Players, stores, system, fx.Context.ItemPalette);
        damage.Register(skeletons.Owns, skeletons.TryApplyDamage);

        var skeletonId = skeletons.SpawnSkeleton(10f, 100f, 0f); // 20 HP; a hit must leave it alive but wounded, not untouched.
        Assert.True(skeletons.Stores.Health.TryGet(skeletonId, out var before));
        var maxHealth = before.State.Maximum;

        SpawnRaw(system, fx, owner.RuntimeId, 9.7f, 100f, 0f, 0.05f, 0f, 0f);
        system.Tick(fx.Clock, fx.Players.Online);

        Assert.True(skeletons.Stores.Health.TryGet(skeletonId, out var after));
        Assert.True(after.State.Current < maxHealth); // dispatch actually applied damage, not a silent no-op
        Assert.Empty(system.Projectiles);
    }
}
