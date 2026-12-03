using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using WCS.Application.Monitoring;
using WCS.Domain.Users;
using WCS.Infrastructure.Monitoring;
using WCS.Infrastructure.Persistence;
using WCS.Tests.Support;

namespace WCS.Tests.Integration;

/// <summary>
/// CR-119: the resource monitoring also shows the WCS application itself – the CPU / memory of its backend process and its storage (installed code + database,
/// with the largest tables and their automatic clean-up). Read only; the database size is judged against configurable thresholds.
/// </summary>
public class Cr119AppProcessTests
{
    private const double GB = 1024d * 1024 * 1024;

    [Fact]
    public void The_process_sampler_reports_memory_threads_and_uptime_and_CPU_from_the_second_sample()
    {
        var s = new AppProcessSampler();
        var now = DateTimeOffset.UtcNow;
        var first = s.Sample(now, 16 * GB);
        Assert.Null(first[MetricKeys.CpuPercent].Value);
        Assert.Equal(MetricReasons.WarmingUp, first[MetricKeys.CpuPercent].ReasonCode);
        Assert.True(first[MetricKeys.MemoryUsedBytes].Value > 0);
        Assert.Equal(first[MetricKeys.MemoryUsedBytes].Value!.Value / (16 * GB) * 100, first[MetricKeys.MemoryPercent].Value!.Value, 6);
        Assert.True(first[MetricKeys.ThreadCount].Value >= 1);
        Assert.True(first[MetricKeys.UptimeSeconds].Value >= 0);
        var x = 0d; for (var i = 0; i < 2_000_000; i++) x += Math.Sqrt(i);                  // some CPU work between the samples
        var second = s.Sample(now.AddSeconds(1), null);
        Assert.InRange(second[MetricKeys.CpuPercent].Value!.Value, 0, 100);
        Assert.Equal(MetricReasons.NoMemoryTotal, second[MetricKeys.MemoryPercent].ReasonCode);
        Assert.True(x > 0);
    }

    [Fact]
    public void The_database_size_is_judged_against_the_configured_thresholds()
    {
        var o = new ResourceMonitoringOptions { DatabaseWarningGb = 5, DatabaseCriticalGb = 20 };
        Assert.Equal(MetricStatus.Normal, MetricStatusEvaluator.Evaluate(MetricKeys.DatabaseBytes, 4.9 * GB, o));
        Assert.Equal(MetricStatus.Warning, MetricStatusEvaluator.Evaluate(MetricKeys.DatabaseBytes, 5 * GB, o));
        Assert.Equal(MetricStatus.Critical, MetricStatusEvaluator.Evaluate(MetricKeys.DatabaseBytes, 20 * GB, o));
        Assert.Equal(MetricStatus.Normal, MetricStatusEvaluator.Evaluate(MetricKeys.StorageBytes, 100 * GB, o));   // only the database has a threshold
    }

    [Fact]
    public void Without_a_storage_measurement_the_application_storage_is_not_measured_and_the_process_is()
    {
        var unavailable = new Dictionary<string, RawMetric>();
        var info = new ProviderInfo("Test", null, null, false, null);
        var provider = new StubProvider(new ProviderResult(MetricSource.Host, unavailable, info));
        var monitor = new ResourceMonitor(provider, provider, Options.Create(new ResourceMonitoringOptions()), new TestClock(), NullLogger<ResourceMonitor>.Instance);
        monitor.Tick();
        var snap = monitor.GetSnapshot();
        Assert.NotNull(snap.App);
        Assert.Equal(MetricSource.App, snap.App![MetricKeys.MemoryUsedBytes].Source);
        Assert.True(snap.App[MetricKeys.MemoryUsedBytes].Value > 0);
        foreach (var k in new[] { MetricKeys.AppBytes, MetricKeys.DatabaseBytes, MetricKeys.StorageBytes })
            Assert.Equal(MetricReasons.NotMeasured, snap.App[k].Reason);
        Assert.NotNull(snap.Storage);
        Assert.Null(snap.Storage!.MeasuredAt);
        Assert.Empty(snap.Storage.Tables);
        Assert.Equal(5 * GB, snap.Storage.DatabaseWarningBytes);
    }

    private sealed class StubProvider(ProviderResult r) : IContainerMetricsProvider, IHostMetricsProvider
    {
        public ProviderResult Sample(DateTimeOffset now) => r;
    }
}

[Collection("Database")]
public class Cr119AppStorageTests(DatabaseFixture fixture)
{
    [Fact]
    public async Task The_storage_probe_measures_the_code_the_database_and_its_largest_tables()
    {
        await using var h = await Harness.CreateAsync(fixture);
        await h.SeedStandardAsync();
        var m = await h.Scoped(sp => sp.GetRequiredService<IAppStorageProbe>().MeasureAsync());
        Assert.True(m.AppBytes > 0);
        Assert.True(m.DatabaseBytes > 0);
        Assert.InRange(m.Tables.Count, 1, AppStorageProbe.TopTables);
        Assert.Equal(m.Tables.OrderByDescending(t => t.Bytes).Select(t => t.Bytes), m.Tables.Select(t => t.Bytes));
        Assert.All(m.Tables, t => Assert.True(t.Bytes > 0 && t.Rows >= 0 && !string.IsNullOrWhiteSpace(t.Name)));
        var probe = await h.Scoped(sp => Task.FromResult((AppStorageProbe)sp.GetRequiredService<IAppStorageProbe>()));
        Assert.Equal(new TableCleanup("Days", 90), probe.CleanupOf("system_log"));
        Assert.Equal(new TableCleanup("Days", 30), probe.CleanupOf("plc_comm_log"));
        Assert.Equal("KeepLatest", probe.CleanupOf("rcs_api_tests")!.Kind);
        Assert.Null(probe.CleanupOf("data_changes"));
    }

    [Fact]
    public async Task The_resources_API_returns_the_application_group_and_the_storage()
    {
        await using var h = await Harness.CreateAsync(fixture);
        await using var f = new DbApiFactory(fixture);
        using (var scope = f.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<WcsDbContext>();
            db.Users.Add(TestUsers.Make("admin1", UserRole.Admin));
            await db.SaveChangesAsync();
        }
        var monitor = f.Services.GetRequiredService<ResourceMonitor>();
        await monitor.MeasureStorageAsync();
        monitor.Tick();
        var c = f.CreateClient().WithClientHeader();
        Assert.Equal(200, await c.LoginAsync("admin1"));
        var d = (await c.SendJsonAsync(HttpMethod.Get, "/api/system/resources")).Root.GetProperty("data");
        var app = d.GetProperty("app");
        Assert.All(app.EnumerateObject(), x => Assert.Equal("App", x.Value.GetProperty("source").GetString()));
        Assert.True(app.GetProperty("databaseBytes").GetProperty("value").GetDouble() > 0);
        Assert.True(app.GetProperty("storageBytes").GetProperty("value").GetDouble() >= app.GetProperty("databaseBytes").GetProperty("value").GetDouble());
        Assert.True(app.GetProperty("memoryUsedBytes").GetProperty("value").GetDouble() > 0);
        var storage = d.GetProperty("storage");
        Assert.Equal(JsonValueKind.String, storage.GetProperty("measuredAt").ValueKind);
        Assert.True(storage.GetProperty("tables").GetArrayLength() > 0);
        Assert.True(storage.GetProperty("databaseWarningBytes").GetDouble() > 0);
    }
}
