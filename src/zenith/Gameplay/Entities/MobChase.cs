using Zenith.Ecs;

namespace Zenith.Gameplay.Entities;

/// <summary>
/// How a walking species moves toward its target (ADR §229): the movement of Falcon's attack goals, at the species'
/// <see cref="MovementProfile.StepPerTick"/>, for a body that Zenith moves kinematically along the ground.
/// <list type="bullet">
/// <item><see cref="Melee"/> is <c>MeleeAttackGoal</c>'s (and <c>melee_box_attack</c>'s): while the target is within the follow range,
/// walk to it. Falcon paths to the target's position and the two bodies push each other apart; Zenith has no push between a mob and a
/// player, so the chaser stops where the bodies touch (<see cref="StopDistance"/>).</item>
/// <item><see cref="Ranged"/> is <c>RangedAttackGoal::_move</c>'s: back away from a target nearer than the attack's minimum radius, follow
/// one beyond its radius or not yet seen for the goal's sight time, otherwise stand and face it.</item>
/// </list>
/// The one piece of state it needs (how long a ranged mob has seen its target) lives in the species' own state component.
/// </summary>
sealed class MobChase(GroundMobBody body, MovementProfile movement, float stopDistance)
{
    /// <summary>Falcon's <c>BACK_AWAY_MARGIN</c>: a ranged mob backs away to half a block beyond its minimum radius.</summary>
    public const float BackAwayMargin = 0.5f;

    public MovementProfile Movement => movement;

    /// <summary>Horizontal distance between the centres at which the mob's body touches the player's: half of both widths.</summary>
    public float StopDistance => stopDistance;

    /// <summary>
    /// One tick of a melee attack goal's movement: false when <paramref name="target"/> is beyond the follow range in 3D (the goal does not
    /// run); otherwise a step toward it until the bodies touch, then the mob looks at it, as the goal sets its look every tick (ADR §230).
    /// </summary>
    public bool Melee(EntityId id, Player.Player target)
    {
        if (!body.ChaseTarget(id, target, movement.FollowRange, stopDistance, movement.StepPerTick)) return false;
        body.Face(id, target);
        return true;
    }

    /// <summary>
    /// One tick of a ranged mob's movement against <paramref name="target"/>, <paramref name="seenTicks"/> being how many ticks in a row it
    /// has seen it. It always ends facing the target, as the goal looks at it every tick.
    /// </summary>
    public void Ranged(EntityId id, Position pos, Player.Player target, RangedAttackProfile ranged, int seenTicks)
    {
        var distanceSquared = GroundMobBody.DistanceSquared(pos, target);
        if (distanceSquared < ranged.RangeMin * ranged.RangeMin)
            body.MoveAway(id, target, ranged.RangeMin - MathF.Sqrt(distanceSquared) + BackAwayMargin, movement.StepPerTick);
        else if (distanceSquared > ranged.Range * ranged.Range || seenTicks < ranged.InSightTicks)
            body.ChaseTarget(id, target, float.PositiveInfinity, stopDistance, movement.StepPerTick);
        body.Face(id, target);
    }
}
