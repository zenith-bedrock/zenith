using Zenith.Ecs;
using Zenith.Gameplay.Entities;
using Zenith.Gameplay.Policy;
using Zenith.Gameplay.Replication;
using Zenith.Gameplay.Runtime;
using Zenith.Gameplay.Survival;
using Zenith.Gameplay.WorldInteraction;
using Zenith.Player;
using Zenith.World;

namespace Zenith.Gameplay.Inventory;

/// <summary>
/// Tick-authoritative owner for <see cref="ItemUseIntent"/> (plan 005 phase H): commits inventory mutations and launches
/// projectiles or fills glass bottles from water using the declarative plans from <see cref="ItemCapabilities"/>.
/// </summary>
[GameSystem("item-use")]
sealed class ItemUseSystem : IGameSystem
{
    private readonly World.World _world;
    private readonly PlayerManager _players;
    private readonly ItemPalette _itemPalette;
    private readonly EnvironmentChangePolicies _environmentPolicies;
    private readonly EntityRuntime _entities;
    private readonly ProjectileSystem? _projectiles;
    private readonly ITransientActorSpawner? _transients;
    private readonly MobEffectSystem? _mobEffects;
    private readonly MobHazardSystem? _mobHazards;

    public ItemUseSystem(
        World.World world,
        PlayerManager players,
        ItemPalette itemPalette,
        EnvironmentChangePolicies environmentPolicies,
        EntityRuntime entities,
        ProjectileSystem? projectiles = null,
        ITransientActorSpawner? transients = null,
        MobEffectSystem? mobEffects = null,
        MobHazardSystem? mobHazards = null)
    {
        _world = world;
        _players = players;
        _itemPalette = itemPalette;
        _environmentPolicies = environmentPolicies;
        _entities = entities;
        _projectiles = projectiles;
        _transients = transients;
        _mobEffects = mobEffects;
        _mobHazards = mobHazards;
    }

    public void Tick(GameClock clock, IReadOnlyList<Player.Player> online)
    {
        foreach (var player in online)
        {
            if (!player.IsInGame || player.IsDead)
            {
                while (player.Intents.TryConsumeItemUse(out _)) { }
                continue;
            }

            while (player.Intents.TryConsumeItemUse(out var use))
                ApplyUse(player, in use, online);
        }
    }

    private void ApplyUse(Player.Player player, in ItemUseIntent use, IReadOnlyList<Player.Player> online)
    {
        if (!PlayerInventory.IsValidHotbarSlot(use.HotbarSlot) || player.SelectedHotbarSlot != use.HotbarSlot)
            return;

        var held = player.Inventory.Get(use.HotbarSlot);
        if (held.IsEmpty || held.Id != use.ExpectedStack)
        {
            player.Client.Inventory.SendInventoryContent(player.Inventory);
            return;
        }

        if (use.HasBlockTarget && ItemCapabilities.IsGlassBottle(_itemPalette, held.Id))
        {
            ApplyGlassBottle(player, in use, held, online);
            return;
        }

        if (ItemCapabilities.TryPlanThrow(_itemPalette, held.Id, out var throwPlan))
            ApplyThrow(player, in use, in throwPlan, online);
    }

    private void ApplyGlassBottle(Player.Player player, in ItemUseIntent use, InventorySlot held, IReadOnlyList<Player.Player> online)
    {
        if (!ItemCapabilities.TryPlanUseOnBlock(_itemPalette, held.Id, _world, use.BlockX, use.BlockY, use.BlockZ, use.Face, out var plan) ||
            !BlockEditSystem.IsWithinReach(player, plan.TargetX, plan.TargetY, plan.TargetZ))
        {
            player.Client.Inventory.SendInventoryContent(player.Inventory);
            return;
        }

        if (player.GameMode == GameMode.Creative)
        {
            if (!HasStack(player.Inventory, plan.Replacement) && player.Inventory.TryAdd(plan.Replacement))
            {
                player.Client.Inventory.SendInventoryContent(player.Inventory);
                _world.Persistence.PersistInventory(player);
            }
            return;
        }

        var snapshot = player.Inventory.CaptureSnapshot();
        if (held.Count == 1)
        {
            player.Inventory.TrySet(use.HotbarSlot, plan.Replacement, 1);
        }
        else
        {
            player.Inventory.TrySet(use.HotbarSlot, held.Id, held.Count - 1);
            if (!player.Inventory.TryAdd(plan.Replacement))
            {
                var x = (int)MathF.Floor(player.PositionX);
                var y = (int)MathF.Floor(player.PositionY);
                var z = (int)MathF.Floor(player.PositionZ);
                if (!FloorDropFanout.TryDeposit(_world, _players, online, x, y, z, plan.Replacement, 1))
                {
                    player.Inventory.RestoreSnapshot(snapshot);
                    player.Client.Inventory.SendInventoryContent(player.Inventory);
                    return;
                }
            }
        }

        player.Client.Inventory.SendInventoryContent(player.Inventory);
        _world.Persistence.PersistInventory(player);
    }

    private void ApplyThrow(Player.Player player, in ItemUseIntent use, in ThrowableUsePlan plan, IReadOnlyList<Player.Player> online)
    {
        if (_projectiles is null)
            return;

        var config = BuildProjectileConfig(in plan);
        if (player.GameMode != GameMode.Creative)
        {
            if (!player.Inventory.TryConsumeOne(use.HotbarSlot))
            {
                player.Client.Inventory.SendInventoryContent(player.Inventory);
                return;
            }

            player.Client.Inventory.SendInventoryContent(player.Inventory);
            _world.Persistence.PersistInventory(player);
        }

        _projectiles.LaunchFromPlayer(in config, player, online);
    }

    private ProjectileConfig BuildProjectileConfig(in ThrowableUsePlan plan)
    {
        switch (plan.Kind)
        {
            case ThrowableKind.Snowball:
                return ProjectileConfig.Snowball;

            case ThrowableKind.Arrow:
                return plan.Potion is { Effects.Count: > 0 } tipped
                    ? ProjectileConfig.TippedArrow(tipped.Effects, _players, _mobEffects)
                    : ProjectileConfig.Arrow;

            case ThrowableKind.SplashPotion:
            {
                var potion = plan.Potion!;
                return ProjectileConfig.SplashPotion(hit =>
                {
                    if (potion.Id == PotionTable.WaterId)
                        PotionSplash.DouseFire(in hit, _world, _environmentPolicies, _entities, _mobHazards);
                    else if (potion.Effects.Count > 0)
                        PotionSplash.ApplyEffects(in hit, potion.Effects, _players, _entities, _mobEffects);
                });
            }

            case ThrowableKind.LingeringPotion:
            {
                var potion = plan.Potion!;
                return ProjectileConfig.LingeringPotion(hit =>
                {
                    if (potion.Id == PotionTable.WaterId)
                        PotionSplash.DouseFire(in hit, _world, _environmentPolicies, _entities, _mobHazards);
                    else if (potion.Effects.Count > 0)
                        _transients?.SpawnAreaEffectCloud(hit.X, hit.Y, hit.Z, potion.Effects, hit.Online);
                });
            }

            default:
                return ProjectileConfig.Snowball;
        }
    }

    private static bool HasStack(PlayerInventory inventory, StackId target)
    {
        for (var i = 0; i < PlayerInventory.FullInventorySize; i++)
            if (inventory.Get(i) is { IsEmpty: false } s && s.Id == target)
                return true;
        return false;
    }
}
