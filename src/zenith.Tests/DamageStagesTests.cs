using Xunit;
using Zenith.Gameplay.Survival;

namespace Zenith.Tests;

/// <summary>
/// ADR §225: one ordered list of damage stages for players and mobs. Each stage declares its bodies; a mob's hit runs only the shared
/// ones; a stage that does not apply to a hit is not named in its breakdown.
/// </summary>
public sealed class DamageStagesTests
{
    [Fact]
    public void The_stages_run_in_this_order_for_these_bodies()
    {
        Assert.Equal(
            [
                (DamageStage.Gate, DamageBodies.Player),
                (DamageStage.Difficulty, DamageBodies.Player),
                (DamageStage.FireImmunity, DamageBodies.Both),
                (DamageStage.Shield, DamageBodies.Player),
                (DamageStage.Armor, DamageBodies.Player),
                (DamageStage.Protection, DamageBodies.Player),
                (DamageStage.Resistance, DamageBodies.Both),
                (DamageStage.Totem, DamageBodies.Player),
            ],
            DamageStages.All.Select(s => (s.Name, s.Bodies)));
    }

    [Fact]
    public void A_mobs_hit_runs_only_the_shared_stages()
    {
        var fx = new IntentTestFixture();
        var body = fx.AddInGamePlayer("stand-in").Body; // a body with no effects; no player is passed, so it is a mob's hit
        var breakdown = new DamageBreakdown(6f);

        var result = DamageStages.Run(new DamageHit(body, null, DamageSource.Generic, null), 6f, breakdown);

        Assert.Equal(DamageVerdict.Continue, result.Verdict);
        Assert.Equal(6f, result.Amount);
        Assert.Equal([DamageStage.Resistance], breakdown.Steps.Select(s => s.Stage));
    }

    [Fact]
    public void A_refusal_ends_the_hit_at_its_stage()
    {
        var fx = new IntentTestFixture();
        var player = fx.AddInGamePlayer("immune");
        player.Effects.ApplyOrRefreshEffect(EffectType.FireResistance, 0, 5000, 0);
        var breakdown = new DamageBreakdown(4f);

        var result = DamageStages.Run(new DamageHit(player.Body, player, DamageSource.Lava, fx.Players), 4f, breakdown);

        Assert.Equal(DamageVerdict.Refused, result.Verdict);
        Assert.Equal(new DamageStep(DamageStage.FireImmunity, 4f, 0f), breakdown.Steps.Single());
    }
}
