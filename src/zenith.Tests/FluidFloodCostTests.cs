using System.Diagnostics;
using Xunit;
using Xunit.Abstractions;
using Zenith.Gameplay.WorldInteraction;
using Zenith.World;

namespace Zenith.Tests;

/// <summary>
/// How much a large flood costs the tick (ADR §171): a flat 3x3-chunk floor with many sources, run until it settles. The cost is held to a
/// budget in work, not in wall-clock time: every tick's changed, scheduled and evaluated cells and the cells its fluid searches read stay
/// within the caps that keep a tick bounded. Those counts are the same on any machine; a millisecond budget inside a test run is not
/// (another test's garbage, a background thread, the OS), so the time is reported, not asserted.
/// </summary>
[Collection(ExclusiveCollection.Name)]
public sealed class FluidFloodCostTests(ITestOutputHelper output)
{
    private const int Floor = 199;
    private const int Level = 200;
    private const int TicksToRun = 400;

    // What this flood costs in all, measured when the work budget replaced the millisecond one: the flood is deterministic, so these are
    // the same on every machine and every run (2268 water cells, 4290 scheduled runs). A change may cost up to a quarter more before the
    // test asks for a conscious new baseline; a search or a fan-out that grows by more than that fails here.
    private const long BaselineEvaluated = 15_876;
    private const long BaselineFluidCellsWalked = 237_266;
    private const double Margin = 1.25;

    private readonly record struct Result(double[] Millis, BlockUpdateWork[] Work, int Water, int Sources, int PeakScheduled, int PeakQueued);

    [Fact]
    public async Task A_flood_over_nine_chunks_keeps_every_tick_inside_the_budget_and_the_queues_under_their_caps()
    {
        var run = await Flood();

        var millis = run.Millis;
        var worst = string.Join(", ", millis.Select((ms, tick) => (ms, tick)).OrderByDescending(t => t.ms).Take(6).Select(t => $"#{t.tick}={t.ms:F1}"));
        output.WriteLine($"worst ticks: {worst}");
        Array.Sort(millis);
        output.WriteLine(
            $"sources={run.Sources} waterCells={run.Water} ticks={TicksToRun} p50={millis[TicksToRun / 2]:F3}ms " +
            $"p99={millis[(int)(TicksToRun * 0.99)]:F3}ms max={millis[^1]:F3}ms peakScheduled={run.PeakScheduled} peakQueued={run.PeakQueued}");

        var peak = new BlockUpdateWork(
            run.Work.Max(w => w.Changed), run.Work.Max(w => w.Scheduled), run.Work.Max(w => w.Evaluated), run.Work.Max(w => w.FluidCellsWalked));
        output.WriteLine($"peak work per tick: {peak}");
        output.WriteLine($"total work: evaluated={run.Work.Sum(w => (long)w.Evaluated)} fluidCellsWalked={run.Work.Sum(w => (long)w.FluidCellsWalked)} scheduled={run.Work.Sum(w => (long)w.Scheduled)} changed={run.Work.Sum(w => (long)w.Changed)}");

        Assert.True(run.Water > run.Sources * 20, "the flood should have spread");
        Assert.True(run.PeakScheduled <= ScheduledTicks.SoftCap);
        Assert.True(run.PeakQueued <= BlockUpdateQueue.SoftCap);

        // The flood really exercised the pipeline, so the budgets below are not met by doing nothing.
        Assert.True(peak.Evaluated > 0 && peak.Scheduled > 0 && peak.FluidCellsWalked > 0, $"the flood did no work: {peak}");
        var totalEvaluated = run.Work.Sum(w => (long)w.Evaluated);
        var totalWalked = run.Work.Sum(w => (long)w.FluidCellsWalked);
        Assert.True(totalEvaluated <= BaselineEvaluated * Margin, $"the flood evaluated {totalEvaluated} cells, over {BaselineEvaluated} by more than a quarter");
        Assert.True(totalWalked <= BaselineFluidCellsWalked * Margin, $"the fluid searches read {totalWalked} cells, over {BaselineFluidCellsWalked} by more than a quarter");

        for (var tick = 0; tick < run.Work.Length; tick++)
        {
            var work = run.Work[tick];
            Assert.True(work.Changed <= BlockUpdateSystem.MaxChangedCellsPerTick, $"tick {tick}: {work}");
            Assert.True(work.Scheduled <= BlockUpdateSystem.MaxScheduledPerTick, $"tick {tick}: {work}");
            Assert.True(work.Evaluated <= BlockUpdateWork.MaxEvaluated, $"tick {tick}: {work}");
            Assert.True(work.FluidCellsWalked <= BlockUpdateWork.MaxFluidCellsWalked, $"tick {tick}: {work}");
        }
    }

    private static async Task<Result> Flood()
    {
        Blocks.EnsureLoaded();
        var fx = new IntentTestFixture();
        for (var cx = -1; cx <= 1; cx++)
            for (var cz = -1; cz <= 1; cz++)
                await fx.World.GetOrCreateColumnAsync(cx, cz);

        for (var x = -16; x < 32; x++)
            for (var z = -16; z < 32; z++)
            {
                fx.World.SetBlock(x, Floor, z, Blocks.Stone);
                for (var y = Level; y < Level + 3; y++) fx.World.SetBlock(x, y, z, Blocks.Air);
            }

        fx.World.BlockUpdates.Clear(); // the floor's own writes are not part of the flood
        var sources = 0;
        for (var x = -12; x < 32; x += 8)
            for (var z = -12; z < 32; z += 8)
            {
                fx.World.SetBlock(x, Level, z, Blocks.Water);
                sources++;
            }

        var system = new BlockUpdateSystem(fx.World, fx.Players, fx.Context.EnvironmentPolicies);
        var millis = new double[TicksToRun];
        var work = new BlockUpdateWork[TicksToRun];
        var peakScheduled = 0;
        var peakQueued = 0;
        for (var i = 0; i < TicksToRun; i++)
        {
            fx.Clock.AdvanceBy(1);
            var start = Stopwatch.GetTimestamp();
            system.Tick(fx.Clock, fx.Players.Online);
            millis[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            work[i] = system.LastTick;
            peakScheduled = Math.Max(peakScheduled, fx.World.ScheduledTicks.Count);
            peakQueued = Math.Max(peakQueued, fx.World.BlockUpdates.Count);
        }

        var water = 0;
        for (var x = -16; x < 32; x++)
            for (var z = -16; z < 32; z++)
                if (Blocks.IsFluid(fx.World.GetBlock(x, Level, z))) water++;

        return new Result(millis, work, water, sources, peakScheduled, peakQueued);
    }
}
