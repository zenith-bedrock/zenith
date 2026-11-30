using Zenith.Gameplay.Ports;
using Zenith.Player;

namespace Zenith.Gameplay.WorldInteraction;

/// <summary>
/// Queues a block break the client predicted (AuthInput predict/creative destroy, PlayerAction, or a destroy-style item use).
/// It reads only the player's dig handoff (<see cref="PlayerDig"/>, which exists for this) and the game mode, so the network
/// thread may call it; the swing a peer sees is relayed when <see cref="BlockEditSystem"/> applies the edit (ADR §183).
/// </summary>
static class BreakRequests
{
    public static bool TrySubmit(Player.Player player, int x, int y, int z)
    {
        if (player.IsDead) return false;

        BlockEditIntent intent;
        if (player.GameMode != GameMode.Creative &&
            player.Dig.TryGetDigAuth(x, y, z, out var started, out var need) &&
            (need > 0 || need == DigIntent.RequiredTicksPending))
        {
            // The break time may still be pending (a start and a predict in one packet): the edit system then times it itself.
            intent = BlockEditIntent.BreakWithDig(x, y, z, started, need);
            // Clear the dig lock and cancel a pending start so a same-packet continue can retarget (§27). The edit must stop the
            // crack whether it succeeds or not: the lock is already gone.
            player.Dig.CancelDigAuthorization(x, y, z);
        }
        else
        {
            // Creative instant break, or a survival break without dig progress (the edit system refuses it if the block takes time).
            intent = BlockEditIntent.Set(x, y, z, World.World.AirRuntimeId) with { SwingOnApply = ArmSwing.Mine };
        }

        if (!intent.IsInWorldBounds()) return false;
        if (!player.Intents.SubmitBlockEdit(intent))
        {
            player.World.Logger?.Debug($"Dropped break from {player.Username}: block-edit queue full.");
            return false;
        }

        player.World.Logger?.Debug($"Break queued from {player.Username} @ {x},{y},{z} dig={intent.DigAuthorized}");
        return true;
    }
}
