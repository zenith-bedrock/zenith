using Zenith.Gameplay.Survival;
using Zenith.Gameplay.Replication;
using System.Collections.Generic;
using Zenith.Binary;
using Zenith.Packets;
using Zenith.Protocol;
using Zenith.Player;
using Zenith.World;
using Zenith.Gameplay.WorldInteraction;

namespace Zenith.Session.Handler;

/// <summary>Partial: see <see cref="InGameSessionHandler"/>.</summary>
partial class InGameSessionHandler
{
    private static void HandleAuthInput(NetworkSession session, ref BinaryStream stream)
    {
        if (!TryDecode<PlayerAuthInputPacket>(session, ref stream, "PlayerAuthInput", out var packet))
            return;
        var player = session.Player;
        if (player is null) return;

        // Death screen: still submit pose so MovementSystem can drain; ignore dig/use/pose modes.
        if (player.IsDead)
        {
            var deadInput = MovementInputState.FromClientAuthInput(
                packet.PositionX,
                packet.PositionY,
                packet.PositionZ,
                packet.Pitch,
                packet.Yaw,
                inputTick: packet.InputTick);
            if (deadInput.IsSecure())
                player.Intents.SubmitMovementInput(deadInput);
            return;
        }

        var input = MovementInputState.FromClientAuthInput(
            packet.PositionX,
            packet.PositionY,
            packet.PositionZ,
            packet.Pitch,
            packet.Yaw,
            sneaking: packet.InputSneaking,
            sprintStart: packet.InputStartSprinting,
            sprintStop: packet.InputStopSprinting,
            missedSwing: packet.InputMissedSwing,
            onGround: packet.InputOnGround,
            inputTick: packet.InputTick,
            forward: packet.MoveVectorY);

        if (!input.IsSecure())
        {
            session.Context.Logger.Warning($"Rejected AuthInput from {player.Username}: non-finite floats.");
            return;
        }

        input.HandledTeleport = packet.InputHandledTeleport;
        player.Intents.SubmitMovementInput(input);

        if (packet.ItemInteraction is { } useItem)
            HandleUseItemInteraction(session, player, useItem);

        if (packet.ItemStackRequest is { } itemStackRequest)
            HandleItemStackRequests(session, player, [itemStackRequest]);

        // AuthInput break order (§27): Abort → Start/Crack → Predict → Continue.
        // Abort-before-Predict clears cancelled dig; Start-before-Predict fixes cancel+redig
        // same-packet; Predict-before-Continue keeps chain-break DigAuthorized intact.
        var actions = packet.BlockActions;

        foreach (var action in actions)
        {
            if (action.Action != PlayerAuthInputPacket.ActionAbortBreak)
                continue;
            // Dig abort on tick — crack Stop + AbortBreak (§54). Do not dequeue BlockEditIntent.
            if (!player.Dig.SubmitDigAbort(action.BlockX, action.BlockY, action.BlockZ))
                session.Context.Logger.Debug($"Dropped dig abort from {player.Username}: dig queue full.");
        }

        foreach (var action in actions)
        {
            if (action.Action is PlayerAuthInputPacket.ActionStartBreak
                or PlayerAuthInputPacket.ActionCrackBreak)
            {
                HandleBreakProgress(
                    session, player, action.Action, action.BlockX, action.BlockY, action.BlockZ);
            }
        }

        foreach (var action in actions)
        {
            if (action.Action is PlayerAuthInputPacket.ActionPredictDestroy
                or PlayerActionPacket.ActionCreativeDestroy)
            {
                session.Context.Logger.Debug(
                    $"AuthInput break from {player.Username}: action={action.Action} @ {action.BlockX},{action.BlockY},{action.BlockZ}");
                BreakRequests.TrySubmit(player, action.BlockX, action.BlockY, action.BlockZ);
            }
        }

        foreach (var action in actions)
        {
            if (action.Action == PlayerAuthInputPacket.ActionContinueDestroy)
            {
                HandleBreakProgress(
                    session, player, action.Action, action.BlockX, action.BlockY, action.BlockZ);
            }
        }

        RefreshDigActivityFromAuthInput(player, session.Context.Clock.CurrentTick, packet);
    }

    private static void RefreshDigActivityFromAuthInput(
        Player.Player player,
        ulong tick,
        PlayerAuthInputPacket packet)
    {
        // Holding mine often sets MissedSwing and/or PerformBlockActions; crack_break can be sparse.
        if (packet.InputMissedSwing || packet.InputPerformBlockActions)
            _ = player.Dig.SubmitDigActivityForActive(tick);

        foreach (var action in packet.BlockActions)
        {
            if (player.Dig.IsBreakTarget(action.BlockX, action.BlockY, action.BlockZ))
            {
                _ = player.Dig.SubmitDigActivity(action.BlockX, action.BlockY, action.BlockZ, tick);
                return;
            }
        }
    }

    private static void HandlePlayerAction(NetworkSession session, ref BinaryStream stream)
    {
        var packet = DataPacket.From<PlayerActionPacket>(ref stream);
        var player = session.Player;
        if (player is null) return;

        if (packet.Action == PlayerActionPacket.ActionHandledTeleport)
        {
            player.Intents.SubmitHandledTeleport();
            return;
        }

        // The client finished loading a dimension (ADR §303); while it loads, action 13 means the same, as Falcon reads it.
        if (packet.Action == PlayerActionPacket.ActionDimensionChangeSuccess ||
            (packet.Action == PlayerActionPacket.ActionCreativeDestroy && player.AwaitingDimensionChange))
        {
            player.Intents.SubmitDimensionChangeDone();
            return;
        }

        if (packet.Action == PlayerActionPacket.ActionRespawn)
        {
            if (player.IsDead)
                player.Intents.SubmitRespawn();
            return;
        }

        if (player.IsDead) return;

        if (packet.Action is not (PlayerActionPacket.ActionCreativeDestroy or PlayerActionPacket.ActionPredictDestroy))
        {
            if (packet.Action is not (PlayerActionPacket.ActionStartItemUseOn or PlayerActionPacket.ActionStopItemUseOn))
            {
                session.Context.Logger.Debug(
                    $"PlayerAction ignored from {player.Username}: action={packet.Action}");
            }
            return;
        }

        session.Context.Logger.Debug(
            $"PlayerAction break from {player.Username}: action={packet.Action} @ {packet.BlockX},{packet.BlockY},{packet.BlockZ}");
        BreakRequests.TrySubmit(player, packet.BlockX, packet.BlockY, packet.BlockZ);
    }

    private static void HandleRespawn(NetworkSession session, ref BinaryStream stream)
    {
        var packet = DataPacket.From<RespawnPacket>(ref stream);
        var player = session.Player;
        if (player is null || !player.IsDead) return;

        if (packet.State != RespawnPacket.StateClientReadyToSpawn)
            return;

        player.Intents.SubmitRespawn();
    }

    private static void HandleBreakProgress(
        NetworkSession session,
        Player.Player player,
        int action,
        int x,
        int y,
        int z)
    {
        if (player.GameMode == GameMode.Creative)
            return;

        var tick = session.Context.Clock.CurrentTick;

        // Same-cell crack/continue: refresh activity only — do not re-Start crack.
        if (player.Dig.IsBreakTarget(x, y, z))
        {
            _ = player.Dig.SubmitDigActivity(x, y, z, tick);
            return;
        }

        if (player.Dig.TryGetDigAuth(x, y, z, out _, out _))
            return;

        // The break time is computed on the loop from the authoritative block and held item (ADR §183).
        if (!player.Dig.SubmitDigStart(x, y, z, tick))
            session.Context.Logger.Debug($"Dropped dig start from {player.Username}: dig queue full.");
        else
        {
            var label = action switch
            {
                PlayerAuthInputPacket.ActionStartBreak => "start_break",
                PlayerAuthInputPacket.ActionCrackBreak => "crack_break",
                _ => "continue_destroy"
            };
            session.Context.Logger.Debug($"AuthInput {label} from {player.Username} @ {x},{y},{z}");
        }
    }

}
