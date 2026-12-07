using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using WCS.Application.Abstractions;
using WCS.Application.Plc;
using WCS.Application.Services;
using WCS.Domain.Common;
using WCS.Tests.Support;
using Xunit.Abstractions;

namespace WCS.Tests.Monitoring;

/// <summary>
/// Soak test for 24/7 operation: runs the same loops the hosted services run (scheduler tick, station-request processor, handshake step, buffer-sensor comparison) many times in fresh
/// scopes, as the host does, with the PLC simulator workers running, and measures the managed heap (after a full GC) at checkpoints. A leak shows as a positive slope: the slope is
/// extrapolated to 24 hours at the production tick rates and must stay under a limit. It finds leaks of managed memory (growing collections, undisposed scopes, event handlers); it
/// cannot see leaks inside native libraries beyond the process working-set trend it prints. Cycles: env WCS_SOAK_CYCLES (default 5000; use 20000+ for an overnight run).
/// Skip it in quick runs with: --filter "Category!=Soak".
/// </summary>
[Collection("Database")]
[Trait("Category", "Soak")]
public class SoakMemoryTests(DatabaseFixture fixture, ITestOutputHelper output)
{
    // production tick rates: scheduler 1 s, station processor with it, handshake 250 ms, buffer sensor 2 s (BufferSensor:EvaluateSeconds default)
    private const double SchedulerPerDay = 86_400, HandshakePerDay = 345_600, SensorPerDay = 43_200;
    private const double MaxGrowthMbPerDay = 100;

    private static long Settled()
    {
        for (var i = 0; i < 3; i++) { GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, true, true); GC.WaitForPendingFinalizers(); }
        return GC.GetTotalMemory(true);
    }

    [Fact]
    public async Task The_runtime_loops_do_not_grow_the_managed_heap_over_a_day_of_ticks()
    {
        var cycles = int.TryParse(Environment.GetEnvironmentVariable("WCS_SOAK_CYCLES"), out var c) && c >= 200 ? c : 5000;
        await using var h = await Harness.CreateAsync(fixture);
        await h.SeedStandardAsync(bufferCapacity: 10, stationCapacity: 1);
        await h.StockAsync("F1", RackKind.Full, 3);
        var runtime = h.Services.GetRequiredService<IPlcRuntime>();
        try { if (!runtime.Running) await runtime.StartAsync(CancellationToken.None); } catch (Exception ex) { output.WriteLine("PLC runtime not started: " + ex.Message); }

        var checkpoints = 8; var every = cycles / checkpoints;
        var heap = new List<(int Cycle, double Mb)>(); var rss = new List<double>();
        var proc = Process.GetCurrentProcess();
        var sw = Stopwatch.StartNew();
        for (var i = 1; i <= cycles; i++)
        {
            await h.TickAsync();                                                                                   // scheduler (CR-008A dispatch, RCS pump, retries, ...)
            await h.Scoped(async sp => await sp.GetRequiredService<StationRequestProcessor>().RunOnceAsync());     // PLC station requests
            await h.Scoped(async sp => { await sp.GetRequiredService<HandshakeCoordinator>().StepAsync(CancellationToken.None); return 0; });
            if (i % 2 == 0) await h.Scoped(async sp => await sp.GetRequiredService<BufferSensorService>().EvaluateAsync());   // CR-142
            if (i % 40 == 0) await h.CreateTaskAsync("BP05", "F5", "soak-" + i);                                  // some real work: a task now and then

            if (i % every == 0)
            {
                var mb = Settled() / 1048576.0; proc.Refresh();
                heap.Add((i, mb)); rss.Add(proc.WorkingSet64 / 1048576.0);
                output.WriteLine($"cycle {i,6}: managed heap {mb,7:F1} MB, working set {proc.WorkingSet64 / 1048576.0,7:F1} MB, {sw.Elapsed.TotalSeconds,6:F0} s");
            }
        }

        // the first checkpoint is warm-up (JIT, caches, pools); the slope is taken over the rest
        var pts = heap.Skip(1).ToList();
        var n = pts.Count; var mx = pts.Average(p => (double)p.Cycle); var my = pts.Average(p => p.Mb);
        var slopeMbPerCycle = pts.Sum(p => (p.Cycle - mx) * (p.Mb - my)) / pts.Sum(p => Math.Pow(p.Cycle - mx, 2));
        var perDay = slopeMbPerCycle * SchedulerPerDay;                                      // one cycle = one scheduler tick (the 250 ms and 2 s loops are in the same cycle)
        var rssSlope = rss.Skip(1).Zip(pts, (r, p) => (r, p.Cycle)).ToList();
        var rssPerCycle = rssSlope.Count > 1 ? (rssSlope.Last().r - rssSlope.First().r) / (rssSlope.Last().Cycle - rssSlope.First().Cycle) : 0;
        output.WriteLine($"SLOPE managed heap {slopeMbPerCycle * 1024:F3} KB/cycle -> {perDay:F1} MB per 24 h at 1 tick/s ({cycles} cycles, {sw.Elapsed.TotalSeconds:F0} s). Working set trend {rssPerCycle * SchedulerPerDay:F0} MB per 24 h (informational: includes the allocator and other tests' pools).");
        output.WriteLine($"Loops per day: scheduler {SchedulerPerDay:N0}, handshake {HandshakePerDay:N0}, buffer sensor {SensorPerDay:N0}.");

        if (runtime.Running) await runtime.StopAsync();
        Assert.True(perDay < MaxGrowthMbPerDay, $"managed heap grows {perDay:F1} MB per 24 h (limit {MaxGrowthMbPerDay} MB): a loop keeps references it should release. See the checkpoints in the test output.");
    }
}
