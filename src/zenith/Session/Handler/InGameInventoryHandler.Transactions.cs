using Zenith.Gameplay.Inventory;
using Zenith.Binary;
using Zenith.Packets;
using Zenith.Player;

namespace Zenith.Session.Handler;

/// <summary>
/// Legacy InventoryTransaction: decoded here, checked on the loop. Held-stack claims travel with the action they precede; the legacy
/// drop travels as the client described it (ADR §183).
/// </summary>
partial class InGameSessionHandler
{
    private static void HandleInventoryTransaction(NetworkSession session, ref BinaryStream stream)
    {
        if (!TryDecode<InventoryTransactionPacket>(session, ref stream, "InventoryTransaction", out var packet))
            return;
        var player = session.Player;
        if (player is null || player.IsDead) return;

        switch (packet.TransactionType)
        {
            case InventoryTransactionPacket.TypeNormal:
                HandleNormalInventoryTransaction(session, player, packet);
                break;

            case InventoryTransactionPacket.TypeMismatch:
                // The client explicitly reports a predicted transaction mismatch. Do not infer
                // a mutation from it: push the current authoritative view back instead.
                RefuseInventoryRequest(session, player, packet.LegacyRequestId,
                    respond: IsCorrelatableLegacyRequest(packet.LegacyRequestId), "client reported a transaction mismatch");
                break;

            case InventoryTransactionPacket.TypeItemUse:
                if (packet.Hand != InventoryTransactionPacket.HandMainhand)
                {
                    session.Context.Logger.Debug($"Rejected UseItem from unsupported hand {packet.Hand} for {player.Username}.");
                    break;
                }

                HandleUseItem(
                    session,
                    player,
                    packet.UseActionType,
                    packet.BlockX,
                    packet.BlockY,
                    packet.BlockZ,
                    packet.BlockFace,
                    packet.HotbarSlot,
                    packet.ClickedBlockRuntimeId,
                    packet.ClickY,
                    packet.HeldItem);
                break;

            case InventoryTransactionPacket.TypeItemUseOnActor:
                if (packet.ActorActionType is not (InventoryTransactionPacket.ActorAttack or InventoryTransactionPacket.ActorInteract))
                {
                    session.Context.Logger.Debug(
                        $"Rejected ItemUseOnActor: unknown action {packet.ActorActionType} from {player.Username}.");
                    break;
                }

                if (!PlayerInventory.IsValidHotbarSlot(packet.HotbarSlot))
                {
                    session.Context.Logger.Debug($"Rejected ItemUseOnActor: hotbar {packet.HotbarSlot}");
                    break;
                }

                var onActor = packet.ActorActionType == InventoryTransactionPacket.ActorAttack
                    ? HeldAction.Attack(packet.HotbarSlot, ToClaim(packet.HeldItem), packet.TargetActorRuntimeId)
                    : HeldAction.Interact(packet.HotbarSlot, ToClaim(packet.HeldItem), packet.TargetActorRuntimeId);
                if (!player.Intents.SubmitHeldAction(onActor))
                    session.Context.Logger.Debug($"Dropped ItemUseOnActor from {player.Username}: held-action queue full.");
                break;

            case InventoryTransactionPacket.TypeItemRelease:
                if (packet.ReleaseActionType != InventoryTransactionPacket.ReleaseActionRelease)
                {
                    session.Context.Logger.Debug(
                        $"Rejected ItemRelease: unknown action {packet.ReleaseActionType} from {player.Username}.");
                    break;
                }

                if (!PlayerInventory.IsValidHotbarSlot(packet.HotbarSlot))
                {
                    session.Context.Logger.Debug($"Rejected ItemRelease: hotbar {packet.HotbarSlot}");
                    break;
                }

                if (!player.Intents.SubmitHeldAction(HeldAction.Release(packet.HotbarSlot, ToClaim(packet.HeldItem))))
                    session.Context.Logger.Debug($"Dropped ItemRelease from {player.Username}: held-action queue full.");
                break;
        }
    }

    /// <summary>
    /// Bedrock still uses a Normal inventory transaction for the hotkey/drop-outside-menu path. Only its canonical two-action
    /// conservation shape is accepted, and only its shape is checked here; whether the slot really holds what the client said is
    /// checked on the loop. Other Normal transactions (book edits and legacy UI traffic) are resynchronised rather than guessed at.
    /// </summary>
    private static void HandleNormalInventoryTransaction(
        NetworkSession session,
        Player.Player player,
        InventoryTransactionPacket packet)
    {
        var correlatable = IsCorrelatableLegacyRequest(packet.LegacyRequestId);
        // Emptying the source may carry no legacy id. Nonempty remainders still use the correlatable legacy form.
        if ((packet.LegacyRequestId != 0 && (!packet.HasLegacySetItemSlots || !correlatable)) ||
            !TryReadLegacyDrop(packet, out var claim))
        {
            RefuseInventoryRequest(session, player, packet.LegacyRequestId, respond: correlatable, "unsupported Normal inventory transaction");
            return;
        }

        if (!player.Intents.SubmitInventoryStack(InventoryStackIntent.LegacyDropRequest(packet.LegacyRequestId, claim)))
            RefuseInventoryRequest(session, player, packet.LegacyRequestId, respond: correlatable, "inventory-stack queue full");
    }

    /// <summary>
    /// Protocol 2168 uses even negative legacy IDs as correlatable ItemStackResponse request
    /// identifiers. Keep this predicate shared by accepted and rejected branches so a client
    /// never waits indefinitely after a conservatively rejected legacy transaction.
    /// </summary>
    private static bool IsCorrelatableLegacyRequest(int requestId) =>
        requestId < -1 && (requestId & 1) == 0;

    /// <summary>The two-action drop shape: one inventory slot of the player, and the world slot that was empty receiving a stack.</summary>
    private static bool TryReadLegacyDrop(InventoryTransactionPacket packet, out LegacyDropClaim claim)
    {
        claim = default;
        if (packet.Actions.Length != 2) return false;

        DecodedInventoryTransactionAction? source = null;
        DecodedInventoryTransactionAction? world = null;
        foreach (var action in packet.Actions)
        {
            if (action.SourceType == InventoryTransactionPacket.SourceContainer &&
                action.WindowId == InventoryContentPacket.WindowInventory)
            {
                if (source.HasValue || action.Slot is < 0 or >= PlayerInventory.FullInventorySize)
                    return false;
                source = action;
            }
            else if (action.SourceType == InventoryTransactionPacket.SourceWorld && action.Slot == 0)
            {
                if (world.HasValue || !action.OldItem.IsEmpty)
                    return false;
                world = action;
            }
            else
            {
                return false;
            }
        }

        if (source is not { } slotAction || world is not { } worldAction || worldAction.NewItem.IsEmpty)
            return false;

        claim = new LegacyDropClaim(slotAction.Slot, ToClaim(slotAction.OldItem), ToClaim(slotAction.NewItem), ToClaim(worldAction.NewItem));
        return true;
    }
}
