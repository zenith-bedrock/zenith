using Xunit;
using Zenith.Gameplay.Entities;

namespace Zenith.Tests;

/// <summary>
/// ADR §221: projectiles take the pack's power, gravity, inertia and angle offset, and a skeleton aims as Falcon's MobShooter: the
/// lower pitch whose arc reaches the target.
/// </summary>
public sealed class ProjectileValuesFromPackTests
{
    [Fact]
    public void Projectiles_carry_the_packs_values()
    {
        Assert.Equal(1.6f, ProjectileConfig.Arrow.Power);
        Assert.Equal(0.05f, ProjectileConfig.Arrow.Gravity);
        Assert.Equal((16f, 4f), (ProjectileConfig.Arrow.UncertaintyBase, ProjectileConfig.Arrow.UncertaintyMultiplier));
        Assert.Equal(1.5f, ProjectileConfig.Snowball.Power);
        Assert.Equal(0.03f, ProjectileConfig.Snowball.Gravity);
        Assert.Equal(-20f, ProjectileConfig.SplashPotion(_ => { }).AngleOffset);
        Assert.Equal(0.01f, ProjectileConfig.Arrow.Drag, 5);
    }

    [Theory]
    [InlineData(10f, 0f)]
    [InlineData(14f, 2f)]
    [InlineData(6f, -1.5f)]
    public void The_aim_reaches_the_target_on_a_drag_free_arc(float horizontal, float height)
    {
        const float power = 1.6f, gravity = 0.05f;
        var pitch = SkeletonAim.Pitch(horizontal, height, power, gravity);
        var (dirX, dirY, _) = SkeletonAim.Direction(pitch, -90f); // yaw -90 faces +X
        var (vx, vy) = (dirX * power, dirY * power);

        // Step the arc as the projectile moves (position, then gravity), until it has crossed the horizontal distance.
        float x = 0f, y = 0f;
        while (x < horizontal)
        {
            x += vx;
            y += vy;
            vy -= gravity;
        }

        Assert.InRange(y, height - 1f, height + 1f);
    }

    /// <summary>ADR §224: the numbers come from data/projectiles.json and the skeleton's mobs.json row, which bedrock-data writes from the pack.</summary>
    [Fact]
    public void Flights_and_the_skeletons_ranged_attack_are_read_from_data()
    {
        Assert.Equal(ProjectileFlights.Arrow.Power, ProjectileConfig.Arrow.Power);
        Assert.Equal(1f - ProjectileFlights.Snowball.Inertia, ProjectileConfig.Snowball.Drag, 5);
        Assert.Equal(-20f, ProjectileFlights.LingeringPotion.AngleOffset);

        var ranged = MobDefinitions.Skeleton.Ranged!;
        Assert.Equal((60, 60, 40, 40, 15f), (ranged.IntervalMinTicks, ranged.IntervalMaxTicks, ranged.HardIntervalMinTicks, ranged.HardIntervalMaxTicks, ranged.Range));
        Assert.Equal(60, ranged.IntervalTicks(10f, hard: false));
        Assert.Equal(40, ranged.IntervalTicks(10f, hard: true));
        Assert.Null(MobDefinitions.Zombie.Ranged);
    }

    [Fact]
    public void A_ranged_interval_is_lerped_by_distance_over_the_range()
    {
        var profile = new RangedAttackProfile(20, 60, 10, 30, 10f);
        Assert.Equal(20, profile.IntervalTicks(0f, hard: false));
        Assert.Equal(40, profile.IntervalTicks(5f, hard: false));
        Assert.Equal(60, profile.IntervalTicks(10f, hard: false));
        Assert.Equal(20, profile.IntervalTicks(5f, hard: true));
    }

    [Fact]
    public void A_target_out_of_reach_is_shot_at_forty_five_degrees() =>
        Assert.Equal(SkeletonAim.UnreachablePitch, SkeletonAim.Pitch(1000f, 0f, 1.6f, 0.05f));
}
