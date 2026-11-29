using Zenith.Gameplay.Policy;
using Zenith.Gameplay.Ports;
using System.Collections.Generic;
using Zenith.Gameplay.Runtime;
using Zenith.Player;
using Zenith.World;
using Zenith.Gameplay.Replication;
using Zenith.Gameplay.Survival;
using Zenith.Gameplay.WorldInteraction;

namespace Zenith.Gameplay.Inventory;

/// <summary>
/// Aplica <see cref="InventoryStackIntent"/> no tick e responde ItemStackResponse (same-session).
/// Slot references are resolved against the authoritative open-container session and player UI.
/// </summary>
[GameSystem("inventory")]
sealed class InventorySystem : IGameSystem
{
    private readonly PlayerManager _players;
    private readonly World.World _world;
    private readonly ContainerSessions _windows;
    private readonly StackRequestApplier _requests;

    private readonly ContainerAccessGuard _access;

    /// <param name="containerPolicies">Who may open and use containers; none means nothing can refuse (composition always supplies the permission policy).</param>
    public InventorySystem(
        PlayerManager players, World.World world, RecipeRegistry recipes, CreativeCatalog creative,
        ContainerAccessPolicies? containerPolicies = null)
    {
        _players = players;
        _world = world;
        _access = new ContainerAccessGuard(containerPolicies);
        _windows = new ContainerSessions(world, _access);
        _requests = new StackRequestApplier(players, world, recipes, creative, new InventorySlots(world, _access));
    }

    public void Tick(GameClock clock, IReadOnlyList<global::Zenith.Player.Player> online)
    {
        _access.Tick = clock.CurrentTick;

        // Disconnect is produced by the network lifecycle, but ChestStore opener state remains
        // gameplay-owned. Drain even when the departing player has already left Online.
        while (_players.TryConsumeDisconnectedContainerCleanup(out var disconnected))
        {
            _windows.ReleaseBrewingStandOpener(disconnected);
            ChestLidFanout.ReleaseOpener(online, _world, disconnected);
        }

        // Same reasoning (ADR §104b Adendo): PlayerInventory has no lock, so building its save blob must
        // happen here, on the GameLoop thread that owns its mutation — not directly from the
        // network-close callback, which could otherwise race a concurrent Apply for this same
        // player. Persists whatever was last successfully applied; any intent still queued for a
        // now-departed player is simply never processed, not force-applied post-disconnect.
        while (_players.TryConsumeDisconnectedInventoryPersist(out var departed))
        {
            _world.Persistence.PersistInventory(departed);
            _world.Persistence.PersistPlayerData(departed);
        }

        if (online.Count == 0) return;

        foreach (var player in online)
        {
            if (player.IsInGame && !player.IsDead && player.Windows.RecoverUiToInventory(player.Inventory))
            {
                player.Client.Inventory.SendInventoryContent(player.Inventory);
                player.Client.Inventory.SendUiInventoryContent(player);
                _world.Persistence.PersistInventory(player);
            }
            while (player.Windows.TryConsumeInventoryRequest(out var window, out var stack))
            {
                try
                {
                    // A departed player may still occur in this tick's online snapshot.
                    if (!player.IsInGame) continue;
                    if (stack is { Refusal: { } refusal } refused)
                    {
                        // Refused by the handler: the reply and the resync go out here, in request order (ADR §183).
                        _requests.Refuse(player, refused, refusal);
                        continue;
                    }
                    if (window is { } lifecycle)
                    {
                        if (!player.IsDead || lifecycle.Action == InventoryWindowIntent.Kind.Close)
                            _windows.Apply(player, lifecycle, online);
                    }
                    else if (!player.IsDead && stack is { } transaction)
                    {
                        // A window opened before a right was withdrawn is closed, and what the player tried to do in it is refused.
                        if (_windows.EnforceAccess(player, online))
                            _requests.Apply(player, transaction, online);
                        else
                            _requests.Refuse(player, transaction, "container access withdrawn");
                    }
                }
                finally { player.Windows.CompleteInventoryWindow(); }
            }
        }
    }
}
