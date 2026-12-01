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
    private readonly ProjectileSystem _projectiles;
    private readonly ITransientActorSpawner _transients;
    private readonly LivingBodies _bodies;
    // What a thrown potion does on landing: one handler per kind, shared by every shot (ADR §193).
    private readonly PotionImpact _potions;

    // Where a minecart item put on a rail becomes a minecart (ADR §405).
    private readonly MobSpawner? _spawner;

    /// <summary>A minecart sits a sixteenth above its rail, half a block higher on a slope (Falcon's <c>MinecartItem</c>).</summary>
    internal const float MinecartRailHeight = 0.0625f;
    internal const float MinecartSlopeHeight = 0.5f;

    public ItemUseSystem(
        World.World world,
        PlayerManager players,
        ItemPalette itemPalette,
        EnvironmentChangePolicies environmentPolicies,
        EntityRuntime entities,
        ProjectileSystem projectiles,
        ITransientActorSpawner transients,
        LivingBodies bodies,
        MobSpawner? spawner = null)
    {
        _spawner = spawner;
        _world = world;
        _players = players;
        _itemPalette = itemPalette;
        _environmentPolicies = environmentPolicies;
        _entities = entities;
        _projectiles = projectiles;
        _transients = transients;
        _bodies = bodies;
        _potions = new PotionImpact(world, environmentPolicies, players, bodies, transients);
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

        if (use.HasBlockTarget && ItemCapabilities.IsMinecart(_itemPalette, held.Id))
        {
            ApplyMinecart(player, in use);
            return;
        }

        if (ItemCapabilities.TryPlanThrow(_itemPalette, held.Id, out var throwPlan))
        {
            // Projectiles live in the overworld's actors only (ADR §301): one thrown elsewhere would fly through the overworld.
            if (_world.Dimension.WireId != World.Dimension.OverworldWireId)
            {
                player.Client.Inventory.SendInventoryContent(player.Inventory);
                return;
            }

            ApplyThrow(player, in use, in throwPlan, online);
        }
    }

    /// <summary>
    /// A minecart item used on a rail puts a minecart on it (ADR §405, Falcon's <c>MinecartItem::onUseOnBlock</c>): at the rail's centre,
    /// a sixteenth above it (half a block more on a slope), spending the item outside Creative.
    /// </summary>
    private void ApplyMinecart(Player.Player player, in ItemUseIntent use)
    {
        var rail = _world.GetBlock(use.BlockX, use.BlockY, use.BlockZ);
        if (_spawner is null || !RailShape.IsRail(rail) || !BlockEditSystem.IsWithinReach(player, use.BlockX, use.BlockY, use.BlockZ))
        {
            player.Client.Inventory.SendInventoryContent(player.Inventory);
            return;
        }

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

        var height = MinecartRailHeight + (RailShape.IsAscending(RailShape.DirectionOf(rail)) ? MinecartSlopeHeight : 0f);
        _spawner.Request("minecart", use.BlockX + 0.5f, use.BlockY + height, use.BlockZ + 0.5f);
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

            case ThrowableKind.SplashPotion:
                return ProjectileConfig.SplashPotion(plan.Potion!, _potions.OnSplash);

            case ThrowableKind.LingeringPotion:
                return ProjectileConfig.LingeringPotion(plan.Potion!, _potions.OnLingering);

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
