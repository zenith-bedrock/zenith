using Xunit;
using Zenith.Ecs;
using Zenith.Gameplay.Entities;
using Zenith.Gameplay.Inventory;
using Zenith.Gameplay.Survival;
using Zenith.Player;
using Zenith.World;

namespace Zenith.Tests;

/// <summary>ADR §401: the bow draws on a use, shoots the pack's player arrow on the release, and spends an arrow and durability.</summary>
public sealed class BowTests
{
    private sealed class Rig
    {
        public required IntentTestFixture Fx { get; init; }
        public required ProjectileSystem Projectiles { get; init; }
        public required RangedWeaponSystem Ranged { get; init; }
        public required PlayerSpatialIndex Spatial { get; init; }
        public required StackId Bow { get; init; }
        public required StackId Arrow { get; init; }

        public void Tick()
        {
            Fx.Clock.Advance();
            Fx.TickHeldActions();
            Ranged.Tick(Fx.Clock, Fx.Players.Online);
        }

        public void TickFlight()
        {
            Fx.Clock.Advance();
            Spatial.Rebuild(Fx.Players.Online);
            Projectiles.Tick(Fx.Clock, Fx.Players.Online);
        }

        public void Use(Player.Player player) =>
            Assert.True(player.Intents.SubmitHeldAction(HeldAction.UseItem(player.SelectedHotbarSlot, ClaimOf(player),
                new UseItemRequest(UseItemAction.ClickAir, 0, 0, 0, 0, 0, 0f))));

        public void Release(Player.Player player) =>
            Assert.True(player.Intents.SubmitHeldAction(HeldAction.Release(player.SelectedHotbarSlot, ClaimOf(player))));

        /// <summary>Draws for <paramref name="ticks"/> ticks, then lets go.</summary>
        public void Shoot(Player.Player player, int ticks)
        {
            Use(player);
            Tick();
            for (var i = 0; i < ticks - 1; i++) Tick();
            Release(player);
            Tick();
        }

        private StackClaim ClaimOf(Player.Player player)
        {
            var held = player.Inventory.Get(player.SelectedHotbarSlot);
            return new StackClaim(held.Id.Value, held.Count, held.Id.Aux, 0, 0);
        }
    }

    private static Rig Build(GameMode mode = GameMode.Survival, int arrows = 5, bool inNether = false)
    {
        var fx = new IntentTestFixture();
        var stores = new EntityRuntime();
        var damage = new DamageDispatch();
        var bodies = new LivingBodies(fx.Players, stores, damage);
        var spatial = new PlayerSpatialIndex();
        var projectiles = new ProjectileSystem(fx.World, fx.Players, stores, damage, spatial, new Random(1), bodies);
        var transients = new TransientActorSystem(fx.Players, stores, bodies);
        var rangedWorld = inNether
            ? new World.World(new InMemoryChunkStorage(), terrain: new NetherTerrainProvider(1), level: fx.World.Level, dimensionId: Dimension.NetherWireId)
            : fx.World;
        var ranged = new RangedWeaponSystem(rangedWorld, fx.Players, fx.Context.ItemPalette, fx.Context.EnvironmentPolicies, projectiles, transients, bodies);
        Assert.True(fx.Context.ItemPalette.TryGet(RangedWeapons.Bow, out var bowId));
        Assert.True(fx.Context.ItemPalette.TryGet(ItemNames.Arrow, out var arrowId));
        var rig = new Rig
        {
            Fx = fx, Projectiles = projectiles, Ranged = ranged, Spatial = spatial, Bow = StackId.FromItem(bowId), Arrow = StackId.FromItem(arrowId),
        };
        var archer = fx.AddInGamePlayer("archer", mode);
        archer.Inventory.Clear();
        archer.PositionY = 100f;
        archer.Yaw = -90f; // +X
        Assert.True(archer.Inventory.TrySet(0, rig.Bow, 1));
        if (arrows > 0) Assert.True(archer.Inventory.TrySet(5, rig.Arrow, arrows));
        archer.SelectedHotbarSlot = 0;
        return rig;
    }

    /// <summary>
    /// ADR §301, §401: projectiles live in the overworld's actors only, so a bow in another dimension does not draw, as a throw is refused
    /// there; otherwise its arrow would fly through the overworld.
    /// </summary>
    [Fact]
    public void A_bow_does_not_draw_outside_the_overworld()
    {
        var rig = Build(inNether: true);
        var archer = rig.Fx.Players.Online[0];

        rig.Shoot(archer, 25);

        Assert.Empty(rig.Projectiles.Projectiles);
        Assert.Equal(5, archer.Inventory.Get(5).Count);
    }

    [Theory]
    [InlineData(0, 0f)]
    [InlineData(10, 0.41666f)]
    [InlineData(20, 1f)]
    [InlineData(40, 1f)]
    public void The_draw_force_is_falcons_charge_curve(int ticks, float expected) =>
        Assert.Equal(expected, RangedWeapons.DrawForce(ticks), 4);

    [Fact]
    public void A_full_draw_shoots_the_player_arrow_at_its_power_and_spends_one_arrow_and_one_durability()
    {
        var rig = Build();
        var archer = rig.Fx.Players.Online[0];

        rig.Shoot(archer, 25);

        var id = Assert.Single(rig.Projectiles.Projectiles);
        Assert.True(rig.Projectiles.ProjectileStates.TryGet(id, out var state));
        Assert.True(state.Config.Critical);
        Assert.Equal(ProjectileConfig.PlayerArrow.Power, state.Config.Power);
        Assert.True(rig.Projectiles.Stores.Velocities.TryGet(id, out var velocity));
        var speed = MathF.Sqrt(velocity.X * velocity.X + velocity.Y * velocity.Y + velocity.Z * velocity.Z);
        Assert.InRange(speed, 2.9f, 3.1f); // the pack's 3.0, spread by its uncertainty 1
        Assert.True(velocity.X > 2.8f);
        Assert.Equal(4, archer.Inventory.Get(5).Count);
        Assert.Equal(1, archer.Inventory.Get(0).Id.Damage);
        Assert.False(archer.RangedDraw.Active);
    }

    [Fact]
    public void A_half_draw_shoots_slower_and_is_not_critical()
    {
        var rig = Build();
        var archer = rig.Fx.Players.Online[0];

        rig.Shoot(archer, 10);

        var id = Assert.Single(rig.Projectiles.Projectiles);
        Assert.True(rig.Projectiles.ProjectileStates.TryGet(id, out var state));
        Assert.False(state.Config.Critical);
        Assert.True(rig.Projectiles.Stores.Velocities.TryGet(id, out var velocity));
        Assert.InRange(velocity.X, 1.1f, 1.4f); // 3.0 × 0.4167
    }

    [Fact]
    public void A_release_before_three_ticks_shoots_nothing_and_keeps_the_arrow()
    {
        var rig = Build();
        var archer = rig.Fx.Players.Online[0];

        rig.Shoot(archer, 2);

        Assert.Empty(rig.Projectiles.Projectiles);
        Assert.Equal(5, archer.Inventory.Get(5).Count);
        Assert.Equal(0, archer.Inventory.Get(0).Id.Damage);
    }

    [Fact]
    public void Without_an_arrow_a_survival_bow_does_not_draw()
    {
        var rig = Build(arrows: 0);
        var archer = rig.Fx.Players.Online[0];

        rig.Use(archer);
        rig.Tick();

        Assert.False(archer.RangedDraw.Active);
        rig.Shoot(archer, 25);
        Assert.Empty(rig.Projectiles.Projectiles);
    }

    [Fact]
    public void A_creative_bow_needs_no_arrow_and_spends_nothing()
    {
        var rig = Build(GameMode.Creative, arrows: 0);
        var archer = rig.Fx.Players.Online[0];

        rig.Shoot(archer, 25);

        Assert.Single(rig.Projectiles.Projectiles);
        Assert.Equal(0, archer.Inventory.Get(0).Id.Damage);
    }

    [Fact]
    public void The_offhand_arrows_are_shot_first()
    {
        var rig = Build();
        var archer = rig.Fx.Players.Online[0];
        Assert.True(archer.Inventory.TrySetOffhand(rig.Arrow, 2));

        rig.Shoot(archer, 25);

        Assert.Equal(1, archer.Inventory.Offhand.Count);
        Assert.Equal(5, archer.Inventory.Get(5).Count);
    }

    [Fact]
    public void A_tipped_arrow_carries_its_potion()
    {
        var rig = Build(arrows: 0);
        var archer = rig.Fx.Players.Online[0];
        Assert.True(PotionTable.Default.TryFind("poison", out var poison));
        Assert.True(archer.Inventory.TrySet(7, new StackId(StackKind.Item, rig.Arrow.Value, poison.Id + 1), 3));

        rig.Shoot(archer, 25);

        var id = Assert.Single(rig.Projectiles.Projectiles);
        Assert.True(rig.Projectiles.ProjectileStates.TryGet(id, out var state));
        Assert.Equal(poison, state.Config.Potion);
        Assert.Equal(2, archer.Inventory.Get(7).Count);
    }

    [Fact]
    public void Switching_away_from_the_bow_ends_the_draw()
    {
        var rig = Build();
        var archer = rig.Fx.Players.Online[0];
        rig.Use(archer);
        rig.Tick();
        Assert.True(archer.RangedDraw.Active);

        archer.SelectedHotbarSlot = 1;
        rig.Tick();

        Assert.False(archer.RangedDraw.Active);
        archer.SelectedHotbarSlot = 0;
        rig.Release(archer);
        rig.Tick();
        Assert.Empty(rig.Projectiles.Projectiles);
    }

    /// <summary>ADR §406: Infinity keeps the arrow, and Flame launches it alight.</summary>
    [Fact]
    public void An_infinity_bow_keeps_its_arrow_and_a_flame_bow_shoots_it_alight()
    {
        var rig = Build();
        var archer = rig.Fx.Players.Online[0];
        var bow = ItemEnchantments.With(rig.Bow, EnchantmentRegistry.Current.Require(EnchantmentNames.Infinity), 1);
        bow = ItemEnchantments.With(bow, EnchantmentRegistry.Current.Require(EnchantmentNames.Flame), 1);
        Assert.True(archer.Inventory.TrySet(0, bow, 1));

        rig.Shoot(archer, 25);

        var id = Assert.Single(rig.Projectiles.Projectiles);
        Assert.True(rig.Projectiles.ProjectileStates.TryGet(id, out var state));
        Assert.True(state.OnFire);
        Assert.True(state.Config.PickupCreativeOnly);
        Assert.Equal(5, archer.Inventory.Get(5).Count);
    }

    [Fact]
    public void A_players_arrow_hits_another_player_and_never_its_shooter()
    {
        var rig = Build();
        var archer = rig.Fx.Players.Online[0];
        var target = rig.Fx.AddInGamePlayer("target");
        target.PositionX = 8f;
        target.PositionY = archer.PositionY;
        target.PositionZ = archer.PositionZ;

        rig.Shoot(archer, 25);
        for (var i = 0; i < 10 && rig.Projectiles.Projectiles.Count > 0; i++) rig.TickFlight();

        Assert.Equal(20f, archer.Health);
        Assert.InRange(target.Health, 0f, 14f); // a full-draw hit: ceil(~3 × 2) plus the critical bonus
    }
}
