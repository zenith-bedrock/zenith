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
/// </summary>
[GameSystem("ranged-weapons")]
sealed class RangedWeaponSystem : IGameSystem
{
    private readonly ItemPalette _palette;
    private readonly ProjectileSystem _projectiles;
    private readonly PlayerPersistence _persistence;
    private readonly PotionImpact _potions;

    public RangedWeaponSystem(World.World world, PlayerManager players, ItemPalette palette, EnvironmentChangePolicies policies,
        ProjectileSystem projectiles, ITransientActorSpawner transients, LivingBodies bodies)
    {
        _palette = palette;
        _projectiles = projectiles;
        _persistence = world.Persistence;
        _potions = new PotionImpact(world, policies, players, bodies, transients);
    }

    public void Tick(GameClock clock, IReadOnlyList<Player.Player> online)
    {
        foreach (var player in online)
        {
            if (!player.IsInGame || player.IsDead)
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
            if (draw.Active && (player.SelectedHotbarSlot != draw.Slot || player.Inventory.Get(draw.Slot) != draw.Stack))
                End(player, online);
        }
    }

    private void Start(Player.Player player, in RangedUseIntent use, ulong tick, IReadOnlyList<Player.Player> online)
    {
        if (!PlayerInventory.IsValidHotbarSlot(use.Slot) || player.SelectedHotbarSlot != use.Slot) return;
        var held = player.Inventory.Get(use.Slot);
        if (held != use.Stack || !RangedWeapons.IsBow(_palette, held.Id)) return;
        if (player.RangedDraw.Active) return; // the client repeats the use while it holds the button
        if (RangedWeapons.HasFiniteResources(player) && RangedWeapons.FindArrowSlot(player) < 0) return;

        player.RangedDraw.Begin(use.Slot, held, tick);
        SendUsingItem(player, true, online);
    }

    private void Release(Player.Player player, ulong tick, IReadOnlyList<Player.Player> online)
    {
        var draw = player.RangedDraw;
        if (!draw.Active) return;
        var elapsed = (long)(tick - draw.StartedTick);
        var slot = draw.Slot;
        End(player, online);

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

        if (finite && !RangedWeapons.TryConsumeArrow(player, arrowSlot)) return;
        _projectiles.LaunchFromPlayer(config, player, online, powerScale: force, spread: true, yawOffset: 0f);
        foreach (var peer in online)
            if (peer.IsInGame) peer.Client.World.SendSoundCue(SoundCue.BowShoot, player.PositionX, player.PositionY, player.PositionZ);

        if (finite) WearBow(player, bowSlot);
        _persistence.PersistInventory(player);
    }

    private static void WearBow(Player.Player player, int slot)
    {
        var bow = player.Inventory.Get(slot);
        if (ItemWear.Apply(ItemDurability.Current, bow, RangedWeapons.BowWearPerShot, out var after) == ItemWear.Outcome.NotDurable) return;
        if (!player.Inventory.TrySet(slot, after.IsEmpty ? StackId.Empty : after.Id, after.IsEmpty ? 0 : after.Count)) return;
        player.Client.Inventory.SendInventoryContent(player.Inventory);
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
