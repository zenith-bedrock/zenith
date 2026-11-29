using Zenith.Binary;
using Zenith.Packets;
using Zenith.Player;

namespace Zenith.Session.Handler;

/// <summary>
/// Partial: see <see cref="InGameSessionHandler"/>. Use-item requests are decoded here and interpreted on the game loop
/// (<c>HeldActionSystem</c> and <c>UseItemResolver</c>, ADR §183): this file reads neither the world nor the inventory.
/// </summary>
partial class InGameSessionHandler
{
    // Eating particles/progress are client presentation. They never complete a use or mutate food.
    private static void HandleActorEvent(NetworkSession session, ref BinaryStream stream) =>
        _ = TryDecode<ActorEventPacket>(session, ref stream, "ActorEvent", out _);

    private static void HandleUseItemInteraction(
        NetworkSession session,
        Player.Player player,
        in AuthItemInteraction use)
    {
        if (use.Hand != InventoryTransactionPacket.HandMainhand)
        {
            session.Context.Logger.Debug($"Rejected UseItem from unsupported hand {use.Hand} for {player.Username}.");
            return;
        }

        var face = use.Face is >= 0 and <= 255 ? (byte)use.Face : (byte)0;
        HandleUseItem(
            session,
            player,
            use.ActionType,
            use.BlockX,
            use.BlockY,
            use.BlockZ,
            face,
            use.HotbarSlot,
            use.ClickedBlockRuntimeId,
            use.ClickY,
            use.HeldItem);
    }

    private static void HandleUseItem(
        NetworkSession session,
        Player.Player player,
        int useActionType,
        int blockX,
        int blockY,
        int blockZ,
        byte blockFace,
        int hotbarSlot,
        int clickedBlockRuntimeId,
        float clickY,
        in DecodedTransactionItem heldItem)
    {
        session.Context.Logger.Debug(
            $"UseItem received from {player.Username}: action={useActionType} block={blockX},{blockY},{blockZ} face={blockFace} slot={hotbarSlot}");
        UseItemAction action;
        switch (useActionType)
        {
            case InventoryTransactionPacket.UseClickBlock: action = UseItemAction.ClickBlock; break;
            case InventoryTransactionPacket.UseClickAir: action = UseItemAction.ClickAir; break;
            case InventoryTransactionPacket.UseDestroyBlock: action = UseItemAction.DestroyBlock; break;
            case InventoryTransactionPacket.UseAsAttack: action = UseItemAction.AsAttack; break;
            default:
                session.Context.Logger.Debug($"Rejected UseItem: unknown action {useActionType} from {player.Username}.");
                return;
        }

        if (!PlayerInventory.IsValidHotbarSlot(hotbarSlot))
        {
            session.Context.Logger.Debug($"Rejected UseItem: hotbar {hotbarSlot}");
            return;
        }

        var request = new UseItemRequest(action, blockX, blockY, blockZ, blockFace, clickedBlockRuntimeId, clickY);
        if (!player.Intents.SubmitHeldAction(HeldAction.UseItem(hotbarSlot, ToClaim(heldItem), request)))
            session.Context.Logger.Debug($"Dropped UseItem from {player.Username}: held-action queue full.");
    }
}
