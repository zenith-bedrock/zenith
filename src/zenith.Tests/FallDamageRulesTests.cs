using Xunit;
using Zenith.Gameplay.Survival;

namespace Zenith.Tests;

/// <summary>ADR §217: a landing hurts ceil((fall − 3 − Jump Boost) × the landing block's share).</summary>
public sealed class FallDamageRulesTests
{
    [Theory]
    [InlineData(3f, 0, null, 0f)]
    [InlineData(3.2f, 0, null, 1f)]
    [InlineData(10f, 0, null, 7f)]
    [InlineData(10f, 2, null, 5f)] // Jump Boost II: two more safe blocks
    [InlineData(4.5f, 2, null, 0f)]
    [InlineData(23f, 0, "minecraft:hay_block", 4f)] // 20 × 0.2
    [InlineData(23f, 0, "minecraft:honey_block", 4f)]
    [InlineData(10f, 0, "minecraft:bed", 4f)] // ceil(7 × 0.5)
    [InlineData(40f, 0, "minecraft:slime", 0f)]
    [InlineData(10f, 0, "minecraft:stone", 7f)]
    public void Landing_damage(float fall, int jumpBoost, string? block, float expected) =>
        Assert.Equal(expected, FallDamage.Of(fall, jumpBoost, block));
}
