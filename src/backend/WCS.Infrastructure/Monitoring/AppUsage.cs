using System.Data.Common;
using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using WCS.Application.Monitoring;
using WCS.Infrastructure.Persistence;

namespace WCS.Infrastructure.Monitoring;

/// <summary>
/// CR-119: the storage of the application – the installed code (the application directory) and the WCS database with its largest tables. Read only: PostgreSQL
/// size functions and statistics, nothing is changed. The clean-up shown for a table is the one the application really runs (system log, PLC communication log,
/// RCS API test history); every other table is never cleaned automatically.
/// </summary>
public sealed class AppStorageProbe(WcsDbContext db, IConfiguration config) : IAppStorageProbe
{
    public const int TopTables = 10;

    public async Task<AppStorageMeasure> MeasureAsync(CancellationToken ct = default)
    {
        var app = DirectoryBytes(AppContext.BaseDirectory);
        long? database = null; var tables = new List<TableUsage>();
        var conn = db.Database.GetDbConnection();
        var opened = conn.State != System.Data.ConnectionState.Open;
        if (opened) await conn.OpenAsync(ct);
        try
        {
            await using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "select pg_database_size(current_database())";
                database = Convert.ToInt64(await cmd.ExecuteScalarAsync(ct));
            }
            await using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "select relname, pg_total_relation_size(relid), n_live_tup from pg_stat_user_tables order by 2 desc, 1 limit " + TopTables;
                await using var r = await cmd.ExecuteReaderAsync(ct);
                while (await r.ReadAsync(ct))
                {
                    var name = r.GetString(0);
                    tables.Add(new TableUsage(name, r.GetInt64(1), r.GetInt64(2), CleanupOf(name)));
                }
            }
        }
        finally { if (opened) await conn.CloseAsync(); }
        return new AppStorageMeasure(app, database, tables);
    }

    /// <summary>The automatic clean-up the application runs for a table (see LoggingHostedServices, the PLC runtime and the RCS diagnostics), or null.</summary>
    public TableCleanup? CleanupOf(string table) => table switch
    {
        "system_log" when config.GetValue("Logging:SystemLog:Enabled", true) => new("Days", Math.Max(7, config.GetValue("Logging:SystemLog:RetentionDays", 90))),
        "plc_comm_log" => new("Days", config.GetValue("Plc:LogRetentionDays", 30)),
        "rcs_api_tests" => new("KeepLatest", null),
        _ => null,
    };

    /// <summary>Total size of the files under a directory; null when it cannot be read. Unreadable sub-directories are skipped.</summary>
    public static long? DirectoryBytes(string path)
    {
        try
        {
            var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
            return new DirectoryInfo(path).EnumerateFiles("*", options).Sum(f => f.Length);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }
}

/// <summary>
/// CR-119: CPU and memory of the WCS backend process itself (System.Diagnostics.Process – the same figures on Windows and in a Linux container). CPU is the share
/// of ALL logical processors (100 % = every core busy), measured between two samples; the first sample has no CPU value. PostgreSQL and the web server are
/// separate processes / containers and are not included.
/// </summary>
public sealed class AppProcessSampler
{
    private readonly object _gate = new();
    private (DateTimeOffset At, TimeSpan Cpu)? _prev;

    public IReadOnlyDictionary<string, RawMetric> Sample(DateTimeOffset now, double? machineMemoryTotal)
    {
        using var p = Process.GetCurrentProcess();
        p.Refresh();
        var cpuTime = p.TotalProcessorTime;
        var m = new Dictionary<string, RawMetric>();
        lock (_gate)
        {
            if (_prev is { } prev && now > prev.At)
            {
                var wall = (now - prev.At).TotalSeconds * Environment.ProcessorCount;
                m[MetricKeys.CpuPercent] = RawMetric.Of(Math.Clamp((cpuTime - prev.Cpu).TotalSeconds / wall * 100, 0, 100));
            }
            else m[MetricKeys.CpuPercent] = RawMetric.Unavailable(MetricReasons.WarmingUp);
            _prev = (now, cpuTime);
        }
        var used = (double)p.WorkingSet64;
        m[MetricKeys.MemoryUsedBytes] = RawMetric.Of(used);
        m[MetricKeys.MemoryPercent] = machineMemoryTotal is > 0 ? RawMetric.Of(used / machineMemoryTotal.Value * 100) : RawMetric.Unavailable(MetricReasons.NoMemoryTotal);
        m[MetricKeys.ThreadCount] = RawMetric.Of(p.Threads.Count);
        m[MetricKeys.UptimeSeconds] = RawMetric.Of(Math.Max(0, (now - new DateTimeOffset(p.StartTime.ToUniversalTime(), TimeSpan.Zero)).TotalSeconds));
        return m;
    }
}
