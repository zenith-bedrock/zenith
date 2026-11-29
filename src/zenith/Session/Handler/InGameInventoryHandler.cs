using Zenith.Gameplay.Inventory;
using Zenith.Binary;
using Zenith.Packets;
using Zenith.Player;

namespace Zenith.Session.Handler;

/// <summary>Partial: see <see cref="InGameSessionHandler"/>.</summary>
partial class InGameSessionHandler
{
    private static void HandleInteract(NetworkSession session, ref BinaryStream stream)
    {
        if (!TryDecode<InteractPacket>(session, ref stream, "Interact", out var packet))
            return;
        var player = session.Player;
        if (player is null) return;
        if (packet.Action != InteractPacket.ActionOpenInventory) return;

        // OpenInventory is a self-interaction. Do not turn an arbitrary actor id into a
        // player-container transition; the target identity is part of the Bedrock contract.
        if (packet.TargetActorRuntimeId != player.RuntimeId)
        {
            session.Context.Logger.Debug(
                $"Rejected Interact(OpenInventory): target {packet.TargetActorRuntimeId} is not {player.RuntimeId}.");
            return;
        }

        if (!player.Windows.SubmitWindowIntent(InventoryWindowIntent.OpenInventory()))
            session.Context.Logger.Debug($"Dropped inventory open from {player.Username}: window queue full.");
    }

    private static void HandleContainerClose(NetworkSession session, ref BinaryStream stream)
    {
        if (!TryDecode<ContainerClosePacket>(session, ref stream, "ContainerClose", out var packet))
            return;
        var player = session.Player;
        if (player is null) return;

        if (!player.Windows.SubmitWindowIntent(InventoryWindowIntent.Close(packet.WindowId, packet.WindowType)))
            session.Context.Logger.Debug($"Dropped container close from {player.Username}: window queue full.");
    }

    private static void HandleMobEquipment(NetworkSession session, ref BinaryStream stream)
    {
        if (!TryDecode<MobEquipmentPacket>(session, ref stream, "MobEquipment", out var packet))
            return;
        var player = session.Player;
        if (player is null) return;

        // MobEquipment is only valid for the sender's own actor. It is not a generic
        // peer-equipment update channel in the serverbound direction.
        if (packet.ActorRuntimeId != player.RuntimeId)
        {
            session.Context.Logger.Debug($"Rejected MobEquipment: actor {packet.ActorRuntimeId} is not {player.RuntimeId}.");
            return;
        }

        // Bedrock sends this while moving an item to offhand too. The offhand is owned and moved by
        // the ISR path (container 34), so this is only an echo of that move: it must not change the
        // main hand and is not a second way to write the offhand.
        if (packet.WindowId == MobEquipmentPacket.WindowOffhand)
            return;

        if (packet.WindowId != MobEquipmentPacket.WindowInventory ||
            packet.InventorySlot != packet.HotbarSlot ||
            !PlayerInventory.IsValidHotbarSlot(packet.HotbarSlot))
        {
            RefuseInventoryRequest(session, player, requestId: 0, respond: false,
                $"MobEquipment window={packet.WindowId}, inventory={packet.InventorySlot}, hotbar={packet.HotbarSlot}");
            return;
        }

        // The claim is checked against the authoritative slot on the loop, which then selects it (ADR §183).
        if (!player.Intents.SubmitHeldAction(HeldAction.Select(packet.HotbarSlot, ToClaim(packet.Item))))
            session.Context.Logger.Debug($"Dropped MobEquipment from {player.Username}: held-action queue full.");
    }

    /// <summary>
    /// Hands a refused inventory request to the loop, which replies and resyncs in request order (ADR §183). A client that keeps
    /// sending refused requests faster than the loop can answer them is disconnected rather than left waiting for replies.
    /// </summary>
    private static void RefuseInventoryRequest(
        NetworkSession session, Player.Player player, int requestId, bool respond, string reason)
    {
        session.Context.Logger.Debug($"Inventory request {requestId} from {player.Username} refused: {reason}.");
        if (player.Windows.SubmitInventoryRefusal(InventoryStackIntent.Refused(requestId, reason, respond)))
            return;

        session.Context.Logger.Warning(
            $"{player.Username} has more than {PlayerWindows.MaxPendingRefusals} refused inventory requests waiting; disconnecting.");
        session.DisconnectWithMessage("Too many inventory requests.");
    }

    private static StackClaim ToClaim(in DecodedTransactionItem item) =>
        new(item.NetworkId, item.Count, item.Meta, item.BlockRuntimeId, item.StackNetworkId);

    private static StackClaim ToClaim(in NetworkItemStack item) =>
        new(item.NetworkId, item.Count, item.Meta, item.BlockRuntimeId, item.StackNetworkId);
}
