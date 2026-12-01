using Zenith.Gameplay.Ports;
using Zenith.Gameplay.Replication;
using Zenith.Gameplay.Runtime;
using Zenith.Gameplay.WorldInteraction;
using Zenith.Gameplay.WorldInteraction.Fluids;
using Zenith.Player;
using Zenith.World;

namespace Zenith.Gameplay.Inventory;

/// <summary>
/// Checks the client's claim about its held stack and turns each held action into the intent its system consumes, on the game loop
/// (ADR §183). It runs after movement (so sneaking is this tick's) and before melee, the entity systems, block edits, buckets, item
/// uses, inventory and hunger, which consume what it submits in the same tick.
/// </summary>
[GameSystem("held-actions")]
sealed class HeldActionSystem(World.World world, ItemPalette palette, BucketItems buckets) : IGameSystem
{
    private readonly UseItemResolver _use = new(world, palette, buckets);

    public void Tick(GameClock clock, IReadOnlyList<Player.Player> online)
    {
        foreach (var player in online)
        {
            while (player.Intents.TryConsumeHeldAction(out var action))
            {
                if (!player.IsInGame) continue;
                // Selecting a slot stays possible on the death screen; every other held action needs a living player.
                if (player.IsDead && action.Kind != HeldActionKind.Select) continue;
                Apply(player, action, online);
            }
        }
    }

    private void Apply(Player.Player player, in HeldAction action, IReadOnlyList<Player.Player> online)
    {
        if (!PlayerInventory.IsValidHotbarSlot(action.HotbarSlot) || !MatchesHeld(player, action.HotbarSlot, action.Claim))
        {
            player.World.Logger?.Debug(
                $"Rejected {action.Kind} from {player.Username}: held stack claim does not match hotbar {action.HotbarSlot}.");
            InventoryResync.Send(player, world);
            return;
        }

        // Hotbar selection is a validated input boundary (ADR §80); it changes no inventory contents.
        player.SelectedHotbarSlot = action.HotbarSlot;

        switch (action.Kind)
        {
            case HeldActionKind.Attack:
                player.Intents.SubmitAttackIntent(action.TargetActorRuntimeId);
                PlayerVisibility.RelaySwingArm(player, online, swing: ArmSwing.Attack);
                break;
            case HeldActionKind.Interact:
                player.Intents.SubmitInteractIntent(action.TargetActorRuntimeId);
                break;
            case HeldActionKind.Release:
                // Release cancels food use and lets a drawn bow go (ADR §401); it never starts another use.
                _ = player.Intents.SubmitCancelFoodUse();
                _ = player.Intents.SubmitRangedUse(RangedUseIntent.Stop);
                break;
            case HeldActionKind.Use:
                _use.Resolve(player, action.HotbarSlot, action.Use, online);
                break;
        }
    }

    /// <summary>
    /// The claim names the authoritative slot: same item, count, meta and block, and, when the client names a server id, the id this
    /// server advertised. A use carries no request id to resolve a predicted (negative) or missing id against, and it moves no items, so
    /// only a positive id is checked (ADR §188); the content match above still has to hold.
    /// </summary>
    private static bool MatchesHeld(Player.Player player, int slot, in StackClaim claim) =>
        player.Client.Inventory.MatchesClaim(player.Inventory.Get(slot), claim, compareCount: true) &&
        (claim.StackNetworkId <= 0 ||
         player.Client.Inventory.MatchesAdvertisedStackNetId(InventorySlotReference.Player(slot), claim.StackNetworkId, requestId: 0));
}
