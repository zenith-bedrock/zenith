using Xunit;
using Zenith.Ecs;
using Zenith.Gameplay.Entities;
using Zenith.Gameplay.Inventory;
using Zenith.Gameplay.Survival;
using Zenith.Player;
using Zenith.World;

namespace Zenith.Tests;

/// <summary>ADR §403: a crossbow loads after 25 ticks of use, keeps its arrow in its user data, and a later use shoots it.</summary>
public sealed class CrossbowTests
{
    private sealed record Rig(IntentTestFixture Fx, ProjectileSystem Projectiles, RangedWeaponSystem Ranged, StackId Crossbow, StackId Arrow)
    {
        public Player.Player Archer => Fx.Players.Online[0];

        public void Tick(int ticks = 1)
        {
            for (var i = 0; i < ticks; i++)
            {
                Fx.Clock.Advance();
                Fx.TickHeldActions();
                Ranged.Tick(Fx.Clock, Fx.Players.Online);
            }
        }

        public void Use()
        {
            var held = Archer.Inventory.Get(Archer.SelectedHotbarSlot);
            Assert.True(Archer.Intents.SubmitHeldAction(HeldAction.UseItem(Archer.SelectedHotbarSlot,
                new StackClaim(held.Id.Value, held.Count, held.Id.Aux, 0, 0), new UseItemRequest(UseItemAction.ClickAir, 0, 0, 0, 0, 0, 0f))));
        }

        public void Release()
        {
            var held = Archer.Inventory.Get(Archer.SelectedHotbarSlot);
            Assert.True(Archer.Intents.SubmitHeldAction(HeldAction.Release(Archer.SelectedHotbarSlot,
                new StackClaim(held.Id.Value, held.Count, held.Id.Aux, 0, 0))));
        }

        public StackId Held => Archer.Inventory.Get(0).Id;
    }

    private static Rig Build(GameMode mode = GameMode.Survival, int arrows = 3, int arrowAux = 0)
    {
        var fx = new IntentTestFixture();
        var stores = new EntityRuntime();
        var damage = new DamageDispatch();
        var bodies = new LivingBodies(fx.Players, stores, damage);
        var projectiles = new ProjectileSystem(fx.World, fx.Players, stores, damage, new PlayerSpatialIndex(), new Random(1), bodies);
        var ranged = new RangedWeaponSystem(fx.World, fx.Players, fx.Context.ItemPalette, fx.Context.EnvironmentPolicies, projectiles,
            new TransientActorSystem(fx.Players, stores, bodies), bodies);
        var palette = fx.Context.ItemPalette;
        var rig = new Rig(fx, projectiles, ranged, StackId.FromItem(palette.Require(RangedWeapons.Crossbow)),
            StackId.FromItem(palette.Require(ItemNames.Arrow), arrowAux));
        var archer = fx.AddInGamePlayer("archer", mode);
        archer.Inventory.Clear();
        archer.PositionY = 100f;
        archer.Yaw = -90f;
        Assert.True(archer.Inventory.TrySet(0, rig.Crossbow, 1));
        if (arrows > 0) Assert.True(archer.Inventory.TrySet(4, rig.Arrow, arrows));
        archer.SelectedHotbarSlot = 0;
        return rig;
    }

    [Fact]
    public void A_crossbow_loads_after_twenty_five_ticks_taking_an_arrow_and_two_durability()
    {
        var rig = Build();
        rig.Use();
        rig.Tick(25); // the use began on the first tick: 24 ticks of use so far
        Assert.False(CrossbowCharge.IsLoaded(rig.Held));
        Assert.True(rig.Archer.RangedDraw.Active);

        rig.Tick();

        Assert.True(CrossbowCharge.TryRead(rig.Held, out var charge));
        Assert.Equal((ItemNames.Arrow, 0), (charge.Name, charge.Aux));
        Assert.Equal(2, rig.Held.Damage);
        Assert.Equal(2, rig.Archer.Inventory.Get(4).Count);
        Assert.False(rig.Archer.RangedDraw.Active);
        Assert.Empty(rig.Projectiles.Projectiles);
    }

    [Fact]
    public void A_crossbow_let_go_before_it_loads_stays_empty_and_keeps_the_arrow()
    {
        var rig = Build();
        rig.Use();
        rig.Tick(10);
        rig.Release();
        rig.Tick(30);

        Assert.False(CrossbowCharge.IsLoaded(rig.Held));
        Assert.Equal(3, rig.Archer.Inventory.Get(4).Count);
    }

    [Fact]
    public void A_loaded_crossbow_shoots_the_packs_crossbow_arrow_critical_and_is_empty_again()
    {
        var rig = Build();
        rig.Use();
        rig.Tick(26);
        rig.Release();
        rig.Tick(10);

        rig.Use();
        rig.Tick();

        var id = Assert.Single(rig.Projectiles.Projectiles);
        Assert.True(rig.Projectiles.ProjectileStates.TryGet(id, out var state));
        Assert.True(state.Config.Critical);
        Assert.Equal(ProjectileConfig.CrossbowArrow.Power, state.Config.Power);
        Assert.Equal(new InventorySlot(rig.Arrow, 1), state.Config.Pickup);
        Assert.True(rig.Projectiles.Stores.Velocities.TryGet(id, out var velocity));
        Assert.InRange(velocity.X, 3.0f, 3.3f);
        Assert.False(CrossbowCharge.IsLoaded(rig.Held));
        Assert.Equal(2, rig.Held.Damage); // the shot itself does not wear it
    }

    /// <summary>ADR §406: Multishot shoots three arrows from one, and only the middle one can be picked up outside Creative.</summary>
    [Fact]
    public void A_multishot_crossbow_shoots_three_arrows_for_one()
    {
        var rig = Build();
        Assert.True(rig.Archer.Inventory.TrySet(0, ItemEnchantments.With(rig.Crossbow, EnchantmentRegistry.Current.Require(EnchantmentNames.Multishot), 1), 1));
        rig.Use();
        rig.Tick(26);
        rig.Tick(10);
        rig.Use();
        rig.Tick();

        Assert.Equal(3, rig.Projectiles.Projectiles.Count);
        Assert.Equal(2, rig.Archer.Inventory.Get(4).Count);
        var pickable = rig.Projectiles.Projectiles.Count(id => rig.Projectiles.ProjectileStates.TryGet(id, out var s) && !s.Config.PickupCreativeOnly);
        Assert.Equal(1, pickable);
    }

    [Fact]
    public void A_crossbow_does_not_fire_within_five_ticks_of_loading()
    {
        var rig = Build();
        rig.Use();
        rig.Tick(26);
        rig.Use();
        rig.Tick(4);

        Assert.Empty(rig.Projectiles.Projectiles);
        Assert.True(CrossbowCharge.IsLoaded(rig.Held));
    }

    [Fact]
    public void A_tipped_arrow_stays_tipped_in_the_crossbow_and_in_flight()
    {
        Assert.True(PotionTable.Default.TryFind("poison", out var poison));
        var rig = Build(arrowAux: poison.Id + 1);
        rig.Use();
        rig.Tick(26);
        Assert.True(CrossbowCharge.TryRead(rig.Held, out var charge));
        Assert.Equal(poison.Id + 1, charge.Aux);

        rig.Tick(10);
        rig.Use();
        rig.Tick();

        var id = Assert.Single(rig.Projectiles.Projectiles);
        Assert.True(rig.Projectiles.ProjectileStates.TryGet(id, out var state));
        Assert.Equal(poison, state.Config.Potion);
    }

    [Fact]
    public void Without_an_arrow_a_survival_crossbow_does_not_load_and_creative_loads_a_plain_one()
    {
        var survival = Build(arrows: 0);
        survival.Use();
        survival.Tick(30);
        Assert.False(CrossbowCharge.IsLoaded(survival.Held));

        var creative = Build(GameMode.Creative, arrows: 0);
        creative.Use();
        creative.Tick(26);
        Assert.True(CrossbowCharge.IsLoaded(creative.Held));
        Assert.Equal(0, creative.Held.Damage);
    }

    [Fact]
    public void The_charge_keeps_the_crossbows_other_user_data_and_survives_a_round_trip()
    {
        var crossbow = StackId.FromItem(1, 0, damage: 7);
        var loaded = CrossbowCharge.Load(crossbow, ItemNames.Arrow, 3, 1234);

        Assert.Equal(7, loaded.Damage);
        Assert.True(CrossbowCharge.TryRead(loaded, out var charge));
        Assert.Equal(new CrossbowCharge.Charge(ItemNames.Arrow, 3, 1234), charge);
        Assert.Equal(crossbow, CrossbowCharge.Unload(loaded));
    }
}
