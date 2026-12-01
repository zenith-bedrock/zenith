using Zenith.Ecs;
using Zenith.Player;

namespace Zenith.Gameplay.Entities;

/// <summary>
/// A species' target choice: the pack's <c>minecraft:behavior.nearest_attackable_target</c> (<see cref="TargetingProfile"/>, ADR §228),
/// run as Falcon's <c>NearestAttackableTargetGoal</c> runs it, once per mob per tick:
/// <list type="number">
/// <item>A chosen target is kept while it is in the game, alive and within <see cref="TargetingProfile.Range"/> in 3D. When the profile
/// says <see cref="TargetingProfile.MustSee"/>, every tick out of sight counts, sight resets the count, and a count above
/// <see cref="TargetingProfile.ForgetTicks"/> drops the target.</item>
/// <item>While a target is kept and the profile says <see cref="TargetingProfile.Reselect"/>, every
/// <see cref="TargetingProfile.ScanInterval"/> ticks the nearest choosable player replaces it if it is another one.</item>
/// <item>A mob with no target (or one that has just dropped its target) looks for one with a 1 in
/// <see cref="TargetingProfile.ScanInterval"/> chance each tick: the nearest player within <see cref="TargetingProfile.PlayerRange"/>,
/// in sight when the profile says so.</item>
/// </list>
/// The per-mob state is the <see cref="TargetSelection"/> in the species' state component; this class keeps none.
/// </summary>
sealed class MobTargetSelector(GroundMobBody body, PlayerManager players, TargetingProfile profile, float eyeHeight, Random random)
{
    public TargetingProfile Profile => profile;

    /// <summary>This tick's target of a mob standing at <paramref name="pos"/>, or null; updates <paramref name="selection"/>.</summary>
    public Player.Player? Select(Position pos, ref TargetSelection selection, IReadOnlyList<Player.Player> online)
    {
        if (selection.PlayerRuntimeId is { } id)
        {
            var kept = players.GetByRuntimeId(id);
            if (kept is not null && Keeps(pos, kept, ref selection))
                return Reselect(pos, kept, ref selection, online);
            selection = default;
        }

        // Falcon's _scanDue: a 1 in scan_interval chance each tick (every tick when the interval is 0).
        if (profile.ScanInterval > 0 && random.Next(profile.ScanInterval) != 0) return null;
        var found = Choose(pos, online);
        if (found is not null) selection = new TargetSelection { PlayerRuntimeId = found.RuntimeId };
        return found;
    }

    /// <summary>Falcon's canContinueToUse: in range, and not out of sight for longer than the forget time.</summary>
    private bool Keeps(Position pos, Player.Player target, ref TargetSelection selection)
    {
        if (!GroundMobBody.IsTargetValid(pos, target, profile.Range, out _)) return false;
        if (!profile.MustSee) return true;
        if (body.CanSee(pos, eyeHeight, target)) selection.UnseenTicks = 0;
        else if (++selection.UnseenTicks > profile.ForgetTicks) return false;
        return true;
    }

    private Player.Player Reselect(Position pos, Player.Player kept, ref TargetSelection selection, IReadOnlyList<Player.Player> online)
    {
        if (!profile.Reselect || ++selection.ReselectTicks < Math.Max(1, profile.ScanInterval)) return kept;
        selection.ReselectTicks = 0;
        var nearest = Choose(pos, online);
        if (nearest is null || nearest.RuntimeId == kept.RuntimeId) return kept;
        selection = new TargetSelection { PlayerRuntimeId = nearest.RuntimeId };
        return nearest;
    }

    private Player.Player? Choose(Position pos, IReadOnlyList<Player.Player> online) =>
        body.FindNearest(pos, eyeHeight, online, profile.PlayerRange, profile.MustSee);
}
