namespace Zenith.Gameplay.Entities;

/// <summary>
/// A mob's aim, as Falcon's MobShooter (ADR §221): the lower pitch of the two that carry a shot of <c>power</c> blocks a tick over
/// <c>horizontal</c> blocks to <c>height</c> under <c>gravity</c>, or 45 degrees up when no pitch reaches.
/// </summary>
static class SkeletonAim
{
    public const float UnreachablePitch = -45f;

    /// <summary>The gaussian spread per unit of the pack's uncertainty.</summary>
    public const float SpreadPerUncertainty = 0.0075f;

    /// <summary>Degrees, negative up, as Bedrock's pitch.</summary>
    public static float Pitch(float horizontal, float height, float power, float gravity)
    {
        const float toDegrees = 180f / MathF.PI;
        if (gravity == 0f) return -MathF.Atan2(height, horizontal) * toDegrees;

        var squared = power * power;
        var discriminant = squared * squared - gravity * (2f * height * squared + horizontal * horizontal * gravity);
        if (discriminant < 0f) return UnreachablePitch;

        var root = MathF.Sqrt(discriminant);
        var high = MathF.Atan2(squared + root, horizontal * gravity) * toDegrees;
        var low = MathF.Atan2(squared - root, horizontal * gravity) * toDegrees;
        return -MathF.Min(high, low);
    }

    /// <summary>The unit look of a pitch and yaw, in degrees.</summary>
    public static (float X, float Y, float Z) Direction(float pitch, float yaw)
    {
        const float toRadians = MathF.PI / 180f;
        var horizontal = MathF.Cos(pitch * toRadians);
        return (-MathF.Sin(yaw * toRadians) * horizontal, -MathF.Sin(pitch * toRadians), MathF.Cos(yaw * toRadians) * horizontal);
    }
}
