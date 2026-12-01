using Zenith.Ecs;
using Zenith.Player;
using Zenith.World;
using Xunit;
using Zenith.Gameplay.Entities;
using Zenith.Gameplay.Survival;

namespace Zenith.Tests;

/// <summary>
/// The iron golem: high health, passive until provoked, then the pack's melee_box_attack with its knockback rules (ADR §230).
/// ECS-authoritative since the Creeper/Enderman/Golem/Fish migration (ADR §132).
/// </summary>
public sealed class GolemSystemTests
{
    private static Position Pos(GolemSystem system, EntityId id)
    {
        Assert.True(system.Stores.Positions.TryGet(id, out var pos));
        return pos;
    }

    private static HealthState Health(GolemSystem system, EntityId id)
    {
        Assert.True(system.Stores.Health.TryGet(id, out var health));
        return health.State;
    }

    [Fact]
    public void Golem_ignores_a_nearby_player_who_never_provoked_it()
    {
        // Phase XXIII-B — vanilla parity: a naturally-spawned Iron Golem is passive by default.
        var fx = new IntentTestFixture();
        var player = fx.AddInGamePlayer("bystander");
        player.PositionX = 0;
        player.PositionZ = 0;
        var system = new GolemSystem(fx.World, fx.Players, new EntityRuntime(), fx.Context.ItemPalette);
        var id = system.SpawnGolem(10, player.PositionY, 0);

        var initialX = Pos(system, id).X;
        system.Tick(fx.Clock, fx.Players.Online);

        Assert.Equal(initialX, Pos(system, id).X);
    }

    [Fact]
    public void Golem_chases_the_player_who_attacked_it()
    {
        var fx = new IntentTestFixture();
        var player = fx.AddInGamePlayer("attacker");
        player.PositionX = 0;
        player.PositionZ = 0;
        var system = new GolemSystem(fx.World, fx.Players, new EntityRuntime(), fx.Context.ItemPalette);
        var id = system.SpawnGolem(10, player.PositionY, 0);

        Assert.True(system.TryApplyDamage(id, DamageSource.MeleeFrom(player.RuntimeId), 5f, fx.Players.Online, fx.Clock.CurrentTick));
        var distanceAfterHit = MathF.Abs(Pos(system, id).X - player.PositionX);
        system.Tick(fx.Clock, fx.Players.Online);

        Assert.True(MathF.Abs(Pos(system, id).X - player.PositionX) < distanceAfterHit);
    }

    [Fact]
    public void Golem_chases_a_player_who_recently_attacked_a_nearby_villager()
    {
        var fx = new IntentTestFixture();
        var player = fx.AddInGamePlayer("villager-attacker");
        player.PositionX = 0;
        player.PositionZ = 0;
        player.LastVillagerAttack = (fx.Clock.CurrentTick, 9f, 0f); // near the golem, not the player
        var system = new GolemSystem(fx.World, fx.Players, new EntityRuntime(), fx.Context.ItemPalette);
        var id = system.SpawnGolem(10, player.PositionY, 0);

        var initialDistance = MathF.Abs(Pos(system, id).X - player.PositionX);
        system.Tick(fx.Clock, fx.Players.Online);

        Assert.True(MathF.Abs(Pos(system, id).X - player.PositionX) < initialDistance);
    }

    [Fact]
    public void Golem_ignores_a_villager_attack_that_happened_far_away()
    {
        var fx = new IntentTestFixture();
        var player = fx.AddInGamePlayer("far-villager-attacker");
        player.PositionX = 0;
        player.PositionZ = 0;
        player.LastVillagerAttack = (fx.Clock.CurrentTick, 500f, 0f); // nowhere near the golem
        var system = new GolemSystem(fx.World, fx.Players, new EntityRuntime(), fx.Context.ItemPalette);
        var id = system.SpawnGolem(10, player.PositionY, 0);

        var initialX = Pos(system, id).X;
        system.Tick(fx.Clock, fx.Players.Online);

        Assert.Equal(initialX, Pos(system, id).X);
    }

    [Fact]
    public void Melee_kill_drops_iron_ingot_and_awards_no_experience()
    {
        var fx = new IntentTestFixture();
        // Creative: this test is about the many-hits-to-kill loot/XP path, not about surviving the
        // Golem's own retaliation. With real hit-invulnerability now enforced (Phase XXIII-B) a
        // Survival player with default health could die to the Golem's counter-attacks partway
        // through 17 rounds, silently truncating the kill — Creative sidesteps that without changing
        // what this test is actually proving.
        var player = fx.AddInGamePlayer("attacker", GameMode.Creative);
        Assert.True(player.Inventory.TrySetItem(0, fx.Context.ItemPalette.Require("minecraft:diamond_sword"), 1));
        var system = new GolemSystem(fx.World, fx.Players, new EntityRuntime(), fx.Context.ItemPalette);
        var id = system.SpawnGolem(player.PositionX + 1, player.PositionY, player.PositionZ);

        for (var i = 0; i < 17; i++) // 100 health / 6 damage-per-hit (diamond sword 8: 13 hits suffice, 17 is slack)
        {
            player.Intents.SubmitAttackIntent();
            system.Tick(fx.Clock, fx.Players.Online);
            fx.Clock.AdvanceBy(11);
        }

        Assert.False(system.Stores.Entities.IsAlive(id));
        Assert.Empty(system.Golems);
        LootAssert.OnlyWhatTheTableAwards(fx.World, fx.Context.ItemPalette, "iron_golem");
        // The pack gives an iron golem no experience: a kill drops no orbs at all.
        Assert.Equal(0, fx.World.ExperienceOrbs.Count);
        Assert.Equal((0, 0), (player.ExperienceLevel, player.ExperiencePoints));
    }

    [Fact]
    public void A_golem_hit_throws_the_player_with_its_packs_knockback_rules()
    {
        // ADR §230: the iron golem's minecraft:apply_knockback_rules preset (horizontal 0.52, vertical 0.39, cap 0.8) is the push its landed
        // melee hit gives, in place of the usual one; the enrage and area slam it once had are not in the pack.
        var fx = new IntentTestFixture();
        var player = fx.AddInGamePlayer("thrown");
        var client = new RecordingClientChannel();
        player.AttachClient(client);
        var system = new GolemSystem(fx.World, fx.Players, new EntityRuntime(), fx.Context.ItemPalette);
        var id = system.SpawnGolem(player.PositionX + 1.5f, player.PositionY, player.PositionZ);
        Assert.True(system.TryApplyDamage(id, DamageSource.MeleeFrom(player.RuntimeId), 1f, fx.Players.Online, fx.Clock.CurrentTick));

        // The golem walks to the player on a path whose re-path timer is random (4–11 ticks, ADR §231), so the first hit can land after
        // one cooldown: the bound is the cooldown plus the longest re-path wait, twice over, not the cooldown alone.
        for (var i = 0; i < MobDefinitions.Golem.Melee!.CooldownTicks + 2 * 11 && player.Health >= 20f; i++)
        {
            fx.Clock.AdvanceBy(1);
            system.Tick(fx.Clock, fx.Players.Online);
        }

        Assert.True(player.Health < 20f);
        var push = Assert.Single(client.Calls, c => c.Call == "SendKnockback");
        Assert.Equal(-0.52f, Assert.IsType<float>(push.Args[1]), 3); // away from the golem, along -X
        Assert.Equal(0.39f, Assert.IsType<float>(push.Args[2]), 3);
        Assert.Equal(new HitKnockback(0.52f, 0.39f, 0.8f), MobDefinitions.Golem.KnockbackRules);
    }

    [Fact]
    public void A_golem_with_no_player_ever_nearby_despawns_after_the_window_elapses()
    {
        var fx = new IntentTestFixture();
        var player = fx.AddInGamePlayer("distant-challenger");
        player.PositionX = 1000;
        player.PositionZ = 1000;
        var system = new GolemSystem(fx.World, fx.Players, new EntityRuntime(), fx.Context.ItemPalette);
        var id = system.SpawnGolem(0, Blocks.FlatSpawnY, 0);

        system.Tick(fx.Clock, fx.Players.Online);
        Assert.Equal(0, system.DespawnCount);

        fx.Clock.AdvanceBy((int)DespawnLifecycle.DefaultDespawnTicks);
        system.Tick(fx.Clock, fx.Players.Online);

        Assert.Equal(1, system.DespawnCount);
        Assert.False(system.Stores.Entities.IsAlive(id));
        Assert.Empty(system.Golems);
    }

    [Fact]
    public void NewInGamePlayerReceivesExistingGolemReplication()
    {
        var fx = new IntentTestFixture();
        var first = fx.AddInGamePlayer("first");
        first.Chunks.Radius = 1;
        first.Chunks.RememberMany([(0, 0)]);
        var system = new GolemSystem(fx.World, fx.Players, new EntityRuntime(), fx.Context.ItemPalette);
        system.SpawnGolem(0, Blocks.FlatSpawnY, 0);
        system.Tick(fx.Clock, fx.Players.Online);
        var before = fx.Transport.Captured.Count;

        var second = fx.AddInGamePlayer("second");
        second.Chunks.Radius = 1;
        second.Chunks.RememberMany([(0, 0)]);
        system.Tick(fx.Clock, fx.Players.Online);
        foreach (var p in fx.Players.Online)
            p.Session.Transport.FlushOutgoing();

        Assert.True(fx.Transport.Captured.Count > before);
        Assert.True(first.IsInGame && second.IsInGame);
    }

    [Fact]
    public void Arrow_can_damage_a_golem_through_the_shared_dispatch()
    {
        var fx = new IntentTestFixture();
        var owner = fx.AddInGamePlayer("hunter");
        var stores = new EntityRuntime();
        var golems = new GolemSystem(fx.World, fx.Players, stores, fx.Context.ItemPalette);
        var damage = new DamageDispatch();
        damage.Register(golems.Owns, golems.TryApplyDamage);
        var projectiles = new ProjectileSystem(fx.World, fx.Players, stores, damage, new PlayerSpatialIndex());
        var id = golems.SpawnGolem(10f, 100f, 0f); // 100 HP; a 4-damage hit must leave it alive but wounded, not untouched.
        var maxHealth = Health(golems, id).Maximum;

        projectiles.TrySpawnFromActor(owner.RuntimeId, 9.7f, 100f, 0f, 0.05f, 0f, 0f, fx.Players.Online);
        projectiles.Tick(fx.Clock, fx.Players.Online);

        Assert.True(Health(golems, id).Current < maxHealth); // dispatch actually applied damage, not a silent no-op
        Assert.Empty(projectiles.Projectiles);
    }
}
