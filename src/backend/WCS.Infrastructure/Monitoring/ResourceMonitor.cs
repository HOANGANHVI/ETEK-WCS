using System.Runtime.InteropServices;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using WCS.Application.Abstractions;
using WCS.Application.Monitoring;

namespace WCS.Infrastructure.Monitoring;

/// <summary>
/// One background sampler for every client: it reads the container and host providers every few seconds, applies the thresholds, and keeps a short in-memory
/// history for the charts. The API only returns the latest sample, so the number of open dashboards does not change the cost. A sample older than three
/// intervals is never served as a current value (every metric turns Unavailable / SAMPLER_STALLED), and nothing is estimated or carried over.
/// </summary>
public sealed class ResourceMonitor(IContainerMetricsProvider container, IHostMetricsProvider host, IOptions<ResourceMonitoringOptions> options, IClock clock,
    ILogger<ResourceMonitor> logger, IServiceScopeFactory? scopes = null) : BackgroundService, IResourceMonitor
{
    private sealed record Sample(DateTimeOffset At, ProviderResult Container, ProviderResult Host, Dictionary<string, Metric> ContainerMetrics, Dictionary<string, Metric> HostMetrics,
        Dictionary<string, Metric> AppMetrics);

    private readonly object _gate = new();
    private readonly Queue<HistoryPoint> _history = new();
    private Sample? _latest;
    // CR-119: the WCS application itself – its process every sample, its storage (code + database) every few minutes
    private readonly AppProcessSampler _process = new();
    private AppStorageMeasure? _storage;
    private DateTimeOffset? _storageAt;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var o = options.Value;
        if (!o.Enabled) { logger.LogInformation("Resource monitoring is disabled (ResourceMonitoring:Enabled=false)"); return; }
        var storage = StorageLoopAsync(stoppingToken);
        try
        {
            await Task.Yield();
            Tick();                                         // primes the CPU counters (a CPU percentage needs two readings)
            await Task.Delay(TimeSpan.FromSeconds(1), stoppingToken);
            Tick();
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(o.EffectiveIntervalSeconds));
            while (await timer.WaitForNextTickAsync(stoppingToken)) Tick();
        }
        catch (OperationCanceledException) { /* shutting down */ }
        await storage;
    }

    /// <summary>CR-119: the storage is measured shortly after the start and then every few minutes (sizes change slowly; a database query every sample is not worth it).</summary>
    private async Task StorageLoopAsync(CancellationToken ct)
    {
        if (scopes is null) return;
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(10), ct);
            using var timer = new PeriodicTimer(TimeSpan.FromMinutes(options.Value.EffectiveStorageIntervalMinutes));
            do await MeasureStorageAsync(ct); while (await timer.WaitForNextTickAsync(ct));
        }
        catch (OperationCanceledException) { /* shutting down */ }
    }

    /// <summary>Measures the storage now (called by the loop; public so tests can drive it). A failure keeps the previous measurement and is logged.</summary>
    public async Task MeasureStorageAsync(CancellationToken ct = default)
    {
        if (scopes is null) return;
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var m = await scope.ServiceProvider.GetRequiredService<IAppStorageProbe>().MeasureAsync(ct);
            lock (_gate) { _storage = m; _storageAt = clock.UtcNow; }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Measuring the application storage failed; the last measurement is kept");
        }
    }

    /// <summary>Takes one sample now (called by the loop; public so tests can drive it without timers).</summary>
    public void Tick()
    {
        var o = options.Value; var now = clock.UtcNow;
        var c = Safe(() => container.Sample(now), MetricSource.Container, "container");
        var h = Safe(() => host.Sample(now), MetricSource.Host, "host");
        var cm = Build(c, now, o); var hm = Build(h, now, o);
        var am = Build(App(now, Value(hm, MetricKeys.MemoryTotalBytes) ?? Value(cm, MetricKeys.MemoryTotalBytes)), now, o);
        var point = new HistoryPoint(now, Value(cm, MetricKeys.CpuPercent), Value(cm, MetricKeys.MemoryPercent), Value(hm, MetricKeys.CpuPercent), Value(hm, MetricKeys.MemoryPercent),
            Value(am, MetricKeys.CpuPercent), Value(am, MetricKeys.MemoryPercent));
        lock (_gate)
        {
            _latest = new Sample(now, c, h, cm, hm, am);
            _history.Enqueue(point);
            while (_history.Count > o.HistoryCapacity) _history.Dequeue();
        }
    }

    /// <summary>CR-119: the metrics of the WCS application – its process (this sample) and its storage (the last measurement).</summary>
    private ProviderResult App(DateTimeOffset now, double? machineMemoryTotal)
    {
        var info = new ProviderInfo("App", RuntimeInformation.OSDescription, null, MonitoringSupport.InContainer(), null);
        Dictionary<string, RawMetric> m;
        try { m = new Dictionary<string, RawMetric>(_process.Sample(now, machineMemoryTotal)); }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Reading the application process metrics failed; they are reported as unavailable");
            m = new Dictionary<string, RawMetric>(MonitoringSupport.AllUnavailable(MetricReasons.ReadFailed, [MetricKeys.CpuPercent, MetricKeys.MemoryUsedBytes, MetricKeys.MemoryPercent, MetricKeys.ThreadCount, MetricKeys.UptimeSeconds]));
        }
        AppStorageMeasure? s; lock (_gate) s = _storage;
        RawMetric Size(long? v) => v is { } x ? RawMetric.Of(x) : RawMetric.Unavailable(MetricReasons.NotMeasured);
        m[MetricKeys.AppBytes] = Size(s?.AppBytes);
        m[MetricKeys.DatabaseBytes] = Size(s?.DatabaseBytes);
        m[MetricKeys.StorageBytes] = Size(s?.AppBytes is { } a && s.DatabaseBytes is { } d ? a + d : null);
        return new ProviderResult(MetricSource.App, m, info);
    }

    private ProviderResult Safe(Func<ProviderResult> read, MetricSource source, string what)
    {
        try { return read(); }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Reading the {What} metrics failed; they are reported as unavailable", what);
            return new ProviderResult(source, MonitoringSupport.AllUnavailable(MetricReasons.ReadFailed, MetricKeys.All), new ProviderInfo("Unknown", RuntimeInformation.OSDescription, null, false, null));
        }
    }

    private static Dictionary<string, Metric> Build(ProviderResult r, DateTimeOffset at, ResourceMonitoringOptions o)
    {
        var d = new Dictionary<string, Metric>();
        foreach (var (key, raw) in r.Metrics)
            d[key] = raw.Value is { } v && double.IsFinite(v)
                ? new Metric(v, MetricKeys.Unit(key), r.Source, MetricStatusEvaluator.Evaluate(key, v, o), at)
                : new Metric(null, MetricKeys.Unit(key), r.Source, MetricStatus.Unavailable, at, raw.ReasonCode ?? MetricReasons.ReadFailed);
        return d;
    }

    private static double? Value(Dictionary<string, Metric> m, string key) => m.TryGetValue(key, out var x) ? x.Value : null;

    public ResourceSnapshot GetSnapshot()
    {
        var o = options.Value; var now = clock.UtcNow;
        Sample? s; HistoryPoint[] history;
        lock (_gate) { s = _latest; history = [.. _history]; }

        if (!o.Enabled || s is null)
        {
            var reason = !o.Enabled ? MetricReasons.Disabled : MetricReasons.NotYetSampled;
            var none = MetricKeys.All.ToDictionary(k => k, k => new Metric(null, MetricKeys.Unit(k), MetricSource.Host, MetricStatus.Unavailable, now, reason));
            var noApp = MetricKeys.App.ToDictionary(k => k, k => new Metric(null, MetricKeys.Unit(k), MetricSource.App, MetricStatus.Unavailable, now, reason));
            return new ResourceSnapshot(now, null, null, o.EffectiveIntervalSeconds, o.Enabled, EnvironmentOf(null, null), none, none, history, noApp, StorageOf(o));
        }

        var age = (now - s.At).TotalSeconds;
        var stale = age > o.EffectiveIntervalSeconds * 3 + 2;
        IReadOnlyDictionary<string, Metric> Serve(Dictionary<string, Metric> m) => !stale ? m
            : m.ToDictionary(kv => kv.Key, kv => new Metric(null, kv.Value.Unit, kv.Value.Source, MetricStatus.Unavailable, kv.Value.LastUpdatedAt, MetricReasons.Stale));
        return new ResourceSnapshot(now, s.At, Math.Round(age, 1), o.EffectiveIntervalSeconds, true, EnvironmentOf(s.Container, s.Host), Serve(s.ContainerMetrics), Serve(s.HostMetrics), history,
            Serve(s.AppMetrics), StorageOf(o));
    }

    private AppStorage StorageOf(ResourceMonitoringOptions o)
    {
        const double gb = 1024d * 1024 * 1024;
        AppStorageMeasure? m; DateTimeOffset? at; lock (_gate) { m = _storage; at = _storageAt; }
        return new AppStorage(at, o.EffectiveStorageIntervalMinutes, o.DatabaseWarningGb * gb, o.DatabaseCriticalGb * gb, m?.Tables ?? []);
    }

    private static EnvironmentInfo EnvironmentOf(ProviderResult? c, ProviderResult? h)
    {
        var inside = c?.Info.InContainer ?? h?.Info.InContainer ?? MonitoringSupport.InContainer();
        var scope = h?.Source ?? MetricSource.Host;
        var platform = h?.Info.Platform ?? c?.Info.Platform ?? (OperatingSystem.IsWindows() ? "Windows" : OperatingSystem.IsLinux() ? "Linux" : "Other");
        // inside a container the machine name is the container id: it is shown as such and never presented as the host name
        var hostname = inside ? null : h?.Info.Hostname ?? Environment.MachineName;
        var containerHost = inside ? Environment.MachineName : null;
        var agentRequired = scope == MetricSource.DockerVm || (inside && platform == "Windows");
        return new EnvironmentInfo(platform, h?.Info.OperatingSystem ?? RuntimeInformation.OSDescription, MonitoringSupport.Arch(), inside,
            c?.Info.Runtime ?? h?.Info.Runtime, hostname, containerHost, scope, agentRequired, h?.Info.Note);
    }
}
