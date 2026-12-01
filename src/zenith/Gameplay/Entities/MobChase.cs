using Zenith.Ecs;
using Zenith.Gameplay.Runtime;

namespace Zenith.Gameplay.Entities;

/// <summary>
/// How a walking species moves toward its target (ADR §229): the movement of Falcon's attack goals, at the species'
/// <see cref="MovementProfile.StepPerTick"/>, walked along a path from its pack navigation (ADR §231).
/// <list type="bullet">
/// <item><see cref="Melee"/> is <c>MeleeAttackGoal</c>'s (and <c>melee_box_attack</c>'s): while the target is within the follow range,
/// path to it. The two bodies push each other apart in Falcon; Zenith has no push between a mob and a player, so the chaser stops where
/// the bodies touch (<see cref="StopDistance"/>).</item>
/// <item><see cref="Ranged"/> is <c>RangedAttackGoal::_move</c>'s: back away from a target nearer than the attack's minimum radius, path to
/// one beyond its radius or not yet seen for the goal's sight time, otherwise stand and face it.</item>
/// </list>
/// The one piece of state it needs (how long a ranged mob has seen its target) lives in the species' own state component; the path
/// lives in the navigator's.
/// </summary>
sealed class MobChase(GroundMobBody body, MobCore mob, MobNavigator navigator)
{
    private readonly MovementProfile movement = mob.Movement;
    private readonly float stopDistance = StopDistanceFor(mob.Definition.CollisionBox.Width);

    /// <summary>Falcon's <c>BACK_AWAY_MARGIN</c>: a ranged mob backs away to half a block beyond its minimum radius.</summary>
    public const float BackAwayMargin = 0.5f;

    public MovementProfile Movement => movement;

    public MobNavigator Navigator => navigator;

    /// <summary>Horizontal distance between the centres at which the mob's body touches the player's: half of both widths.</summary>
    public float StopDistance => stopDistance;

    /// <summary>Where a body <paramref name="width"/> wide touches the player's.</summary>
    public static float StopDistanceFor(float width) => (width + MobCore.PlayerWidth) * 0.5f;

    /// <summary>The mob's own stop distance and step: a baby's are its form's (ADR §233).</summary>
    private float StopOf(EntityId id) => mob.IsBaby(id) ? StopDistanceFor(mob.DefinitionOf(id).CollisionBox.Width) : stopDistance;

    private float StepOf(EntityId id) => mob.StepPerTick(id, movement);

    /// <summary>
    /// One tick of a melee attack goal's movement: false when <paramref name="target"/> is beyond the follow range in 3D (the goal does not
    /// run); otherwise a step along its path toward it until the bodies touch, then the mob looks at it, as the goal sets its look every
    /// tick (ADR §230, §231).
    /// </summary>
    public bool Melee(EntityId id, Player.Player target, GameClock clock)
    {
        if (!body.Stores.Positions.TryGet(id, out var pos)) return false;
        if (!GroundMobBody.IsTargetValid(pos, target, movement.FollowRange, out _))
        {
            navigator.Stop(id);
            return false;
        }

        navigator.MoveToward(id, target.PositionX, target.PositionY, target.PositionZ, StepOf(id), StopOf(id), clock);
        body.Face(id, target);
        return true;
    }

    /// <summary>
    /// One tick of a ranged mob's movement against <paramref name="target"/>, <paramref name="seenTicks"/> being how many ticks in a row it
    /// has seen it. It always ends facing the target, as the goal looks at it every tick.
    /// </summary>
    public void Ranged(EntityId id, Position pos, Player.Player target, RangedAttackProfile ranged, int seenTicks, GameClock clock)
    {
        var distanceSquared = GroundMobBody.DistanceSquared(pos, target);
        if (distanceSquared < ranged.RangeMin * ranged.RangeMin)
        {
            navigator.Stop(id);
            body.MoveAway(id, target, ranged.RangeMin - MathF.Sqrt(distanceSquared) + BackAwayMargin, StepOf(id));
        }
        else if (distanceSquared > ranged.Range * ranged.Range || seenTicks < ranged.InSightTicks)
            navigator.MoveToward(id, target.PositionX, target.PositionY, target.PositionZ, StepOf(id), StopOf(id), clock);
        else
            navigator.Stop(id);
        body.Face(id, target);
    }

    /// <summary>Stops the navigation (a goal that holds the mob still, such as the creeper's swell).</summary>
    public void Stop(EntityId id) => navigator.Stop(id);

    /// <summary>One tick of gravity, except for a climber that held on to a wall this tick (ADR §231).</summary>
    public void ApplyGravity(EntityId id, GameClock clock)
    {
        if (!navigator.ClimbedOn(id, clock.CurrentTick)) body.ApplyGravity(id);
    }
}
