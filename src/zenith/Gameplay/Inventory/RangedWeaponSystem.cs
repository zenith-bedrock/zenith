using Zenith.Gameplay.Entities;
using Zenith.Gameplay.Policy;
using Zenith.Gameplay.Ports;
using Zenith.Gameplay.Runtime;
using Zenith.Gameplay.Survival;
using Zenith.Player;
using Zenith.World;

namespace Zenith.Gameplay.Inventory;

/// <summary>
/// The bow (ADR §401), as Falcon's <c>BowItem</c> over BDS's rules: a use starts the draw when there is an arrow to shoot (or in Creative),
/// the release shoots the pack's player arrow at <c>power × draw</c>, critical at a full draw, and spends one arrow and one point of the
/// bow's durability. Switching away from the bow, or the bow changing, ends the draw. Peers see the draw through the <c>UsingItem</c>
/// flag. It runs after the held-action step, which submits the uses, and after the item-use step.
///
/// The crossbow (ADR §403), as Falcon's <c>CrossbowItem</c>: a use of an unloaded crossbow starts loading when there is an arrow; after
/// <see cref="RangedWeapons.CrossbowLoadTicks"/> of use the arrow moves into the crossbow (<see cref="CrossbowCharge"/>) and the use ends;
/// a use of a loaded crossbow, more than <see cref="RangedWeapons.CrossbowFireDelayTicks"/> after it loaded, shoots the pack's player
/// crossbow arrow at full power, critical, and empties it.
/// </summary>
[GameSystem("ranged-weapons")]
sealed class RangedWeaponSystem : IGameSystem
{
    private readonly ItemPalette _palette;
    private readonly ProjectileSystem _projectiles;
    private readonly PlayerPersistence _persistence;
    private readonly PotionImpact _potions;

    /// <summary>
    /// Projectiles live in the overworld's actors only (ADR §301): a bow drawn in another dimension would shoot through the overworld,
    /// so there it does not draw, as a throw is refused there.
    /// </summary>
    private readonly bool _canLaunch;

    public RangedWeaponSystem(World.World world, PlayerManager players, ItemPalette palette, EnvironmentChangePolicies policies,
        ProjectileSystem projectiles, ITransientActorSpawner transients, LivingBodies bodies)
    {
        _palette = palette;
        _projectiles = projectiles;
        _persistence = world.Persistence;
        _potions = new PotionImpact(world, policies, players, bodies, transients);
        _canLaunch = world.Dimension.WireId == World.Dimension.OverworldWireId;
    }

    public void Tick(GameClock clock, IReadOnlyList<Player.Player> online)
    {
        foreach (var player in online)
        {
            if (!player.IsInGame || player.IsDead || !_canLaunch)
            {
                while (player.Intents.TryConsumeRangedUse(out _)) { }
                if (player.RangedDraw.Active) End(player, online);
                continue;
            }

            while (player.Intents.TryConsumeRangedUse(out var use))
            {
                if (use.Release) Release(player, clock.CurrentTick, online);
                else Start(player, use, clock.CurrentTick, online);
            }

            // The draw belongs to the stack in its slot: switching away or the bow changing (broken, dropped, moved) ends it.
            var draw = player.RangedDraw;
            if (draw.Active && player.SelectedHotbarSlot == draw.Slot && player.Inventory.Get(draw.Slot) == draw.Stack &&
                RangedWeapons.IsCrossbow(_palette, draw.Stack.Id) &&
                clock.CurrentTick - draw.StartedTick >= (ulong)RangedWeapons.CrossbowChargeTicks(draw.Stack.Id))
                LoadCrossbow(player, clock.CurrentTick, online);
            if (draw.Active && (player.SelectedHotbarSlot != draw.Slot || player.Inventory.Get(draw.Slot) != draw.Stack))
                End(player, online);
        }
    }

    private void Start(Player.Player player, in RangedUseIntent use, ulong tick, IReadOnlyList<Player.Player> online)
    {
        if (!PlayerInventory.IsValidHotbarSlot(use.Slot) || player.SelectedHotbarSlot != use.Slot) return;
        var held = player.Inventory.Get(use.Slot);
        if (held != use.Stack || !RangedWeapons.IsRangedWeapon(_palette, held.Id)) return;
        var crossbow = RangedWeapons.IsCrossbow(_palette, held.Id);
        if (crossbow && CrossbowCharge.TryRead(held.Id, out var charge))
        {
            ShootCrossbow(player, use.Slot, held, charge, tick, online);
            return;
        }

        if (player.RangedDraw.Active) return; // the client repeats the use while it holds the button
        if (RangedWeapons.HasFiniteResources(player) && RangedWeapons.FindArrowSlot(player) < 0) return;

        player.RangedDraw.Begin(use.Slot, held, tick);
        SendUsingItem(player, true, online);
        if (crossbow) PlaySound(player, SoundCue.CrossbowLoadingStart, online);
    }

    /// <summary>The crossbow has been in use long enough: the arrow moves into it, it wears, and the use ends (Falcon's <c>onUsingTick</c>).</summary>
    private void LoadCrossbow(Player.Player player, ulong tick, IReadOnlyList<Player.Player> online)
    {
        var slot = player.RangedDraw.Slot;
        End(player, online);
        var finite = RangedWeapons.HasFiniteResources(player);
        var arrowSlot = RangedWeapons.FindArrowSlot(player);
        if (finite && arrowSlot < 0) return;

        // A Creative player with no arrow loads a plain one.
        var arrow = arrowSlot >= 0 ? RangedWeapons.ArrowAt(player, arrowSlot).Id : StackId.FromItem(_palette.Require(ItemNames.Arrow));
        if (finite && !RangedWeapons.TryConsumeArrow(player, arrowSlot)) return;

        var loaded = new InventorySlot(CrossbowCharge.Load(player.Inventory.Get(slot).Id, ItemNames.Arrow, arrow.Aux, tick), 1);
        if (finite && ItemWear.Apply(ItemDurability.Current, loaded, RangedWeapons.CrossbowWearPerLoad, out var worn) != ItemWear.Outcome.NotDurable)
            loaded = worn;
        if (!player.Inventory.TrySet(slot, loaded.IsEmpty ? StackId.Empty : loaded.Id, loaded.IsEmpty ? 0 : loaded.Count)) return;
        player.Client.Inventory.SendInventoryContent(player.Inventory);
        _persistence.PersistInventory(player);
        PlaySound(player, SoundCue.CrossbowLoadingEnd, online);
    }

    /// <summary>A loaded crossbow's use (Falcon's <c>onUse</c>): the arrow leaves at full power, critical, and the crossbow is empty again.</summary>
    private void ShootCrossbow(Player.Player player, int slot, InventorySlot held, CrossbowCharge.Charge charge, ulong tick,
        IReadOnlyList<Player.Player> online)
    {
        if ((long)tick - charge.LoadTick <= RangedWeapons.CrossbowFireDelayTicks) return;
        if (!_palette.TryGet(charge.Name, out var arrowId)) return;

        var finite = RangedWeapons.HasFiniteResources(player);
        var arrow = StackId.FromItem(arrowId, charge.Aux);
        // The loaded arrow comes back when picked up; a Creative shooter's gives nothing (ADR §402).
        var config = ProjectileConfig.CrossbowArrow with
        {
            Critical = true,
            Pickup = finite ? new InventorySlot(arrow, 1) : InventorySlot.Empty,
            PickupCreativeOnly = !finite,
        };
        if (PotionItems.TryResolveTippedArrow(_palette, arrow, out var potion))
            config = config with { Potion = potion, OnHit = _potions.OnTippedArrow };

        if (!player.Inventory.TrySet(slot, CrossbowCharge.Unload(held.Id), held.Count)) return;
        _projectiles.LaunchFromPlayer(config, player, online, powerScale: 1f, spread: true, yawOffset: 0f);
        // Multishot adds two arrows 10 degrees to each side, which only a Creative player may pick up (ADR §406, Falcon's onUse).
        if (ItemEnchantments.LevelOf(held.Id, EnchantmentNames.Multishot) > 0)
        {
            var side = config with { Pickup = InventorySlot.Empty, PickupCreativeOnly = true };
            _projectiles.LaunchFromPlayer(side, player, online, powerScale: 1f, spread: true, yawOffset: -RangedWeapons.MultishotSpreadDegrees);
            _projectiles.LaunchFromPlayer(side, player, online, powerScale: 1f, spread: true, yawOffset: RangedWeapons.MultishotSpreadDegrees);
        }
        player.Client.Inventory.SendInventoryContent(player.Inventory);
        _persistence.PersistInventory(player);
        PlaySound(player, SoundCue.CrossbowShoot, online);
    }

    private void Release(Player.Player player, ulong tick, IReadOnlyList<Player.Player> online)
    {
        var draw = player.RangedDraw;
        if (!draw.Active) return;
        var elapsed = (long)(tick - draw.StartedTick);
        var slot = draw.Slot;
        var bow = RangedWeapons.IsBow(_palette, draw.Stack.Id);
        End(player, online);
        // A crossbow let go before it loaded stays empty.
        if (!bow) return;

        var force = RangedWeapons.DrawForce(elapsed);
        if (elapsed < RangedWeapons.BowMinimumTicks || force < RangedWeapons.MinimumDraw) return;
        Shoot(player, slot, force, online);
    }

    private void Shoot(Player.Player player, int bowSlot, float force, IReadOnlyList<Player.Player> online)
    {
        var finite = RangedWeapons.HasFiniteResources(player);
        var arrowSlot = RangedWeapons.FindArrowSlot(player);
        if (finite && arrowSlot < 0) return;

        // The arrow shot is the one picked up again (ADR §402); a Creative shooter's arrow gives nothing back.
        var config = ProjectileConfig.PlayerArrow with
        {
            Critical = force >= 1f,
            Pickup = arrowSlot >= 0 ? RangedWeapons.ArrowAt(player, arrowSlot) with { Count = 1 } : InventorySlot.Empty,
            PickupCreativeOnly = !finite,
        };
        if (arrowSlot >= 0 && PotionItems.TryResolveTippedArrow(_palette, RangedWeapons.ArrowAt(player, arrowSlot).Id, out var potion))
            config = config with { Potion = potion, OnHit = _potions.OnTippedArrow };

        // The bow's enchantments (ADR §406, Falcon's applyBowEnchantments): Power raises the arrow's damage, Flame launches it alight,
        // Infinity keeps the arrow, which then gives nothing back.
        var bow = player.Inventory.Get(bowSlot).Id;
        config = WithPower(config, ItemEnchantments.LevelOf(bow, EnchantmentNames.Power));
        if (ItemEnchantments.LevelOf(bow, EnchantmentNames.Flame) > 0) config = config with { LaunchOnFire = true };
        var infinity = ItemEnchantments.LevelOf(bow, EnchantmentNames.Infinity) > 0;
        if (infinity) config = config with { Pickup = InventorySlot.Empty, PickupCreativeOnly = true };

        if (finite && !infinity && !RangedWeapons.TryConsumeArrow(player, arrowSlot)) return;
        _projectiles.LaunchFromPlayer(config, player, online, powerScale: force, spread: true, yawOffset: 0f);
        PlaySound(player, SoundCue.BowShoot, online);

        if (finite) WearBow(player, bowSlot);
        _persistence.PersistInventory(player);
    }

    /// <summary>Power adds 0.5 × level + 0.5 to the arrow's damage per unit of speed (Falcon: <c>mBaseDamage += power × 0.5 + 0.5</c>).</summary>
    internal static ProjectileConfig WithPower(ProjectileConfig config, int power) =>
        power <= 0 || config.ImpactDamage is not { } impact
            ? config
            : config with { ImpactDamage = impact with { PowerMultiplier = impact.PowerMultiplier + power * 0.5f + 0.5f } };

    private static void WearBow(Player.Player player, int slot)
    {
        var bow = player.Inventory.Get(slot);
        if (ItemWear.Apply(ItemDurability.Current, bow, RangedWeapons.BowWearPerShot, out var after) == ItemWear.Outcome.NotDurable) return;
        if (!player.Inventory.TrySet(slot, after.IsEmpty ? StackId.Empty : after.Id, after.IsEmpty ? 0 : after.Count)) return;
        player.Client.Inventory.SendInventoryContent(player.Inventory);
    }

    private static void PlaySound(Player.Player player, SoundCue cue, IReadOnlyList<Player.Player> online)
    {
        foreach (var peer in online)
            if (peer.IsInGame) peer.Client.World.SendSoundCue(cue, player.PositionX, player.PositionY, player.PositionZ);
    }

    private static void End(Player.Player player, IReadOnlyList<Player.Player> online)
    {
        player.RangedDraw.End();
        SendUsingItem(player, false, online);
    }

    private static void SendUsingItem(Player.Player player, bool usingItem, IReadOnlyList<Player.Player> online)
    {
        foreach (var peer in online)
            if (peer.IsInGame)
                peer.Client.Entity.SendActorFlags((ulong)player.RuntimeId, player.IsSneaking, player.IsSprinting, usingItem, player.IsSwimming,
                    player.BurnTicks > 0);
    }
}
