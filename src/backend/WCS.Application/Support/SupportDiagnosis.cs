namespace WCS.Application.Support;

/// <summary>CR-139: options of the operator support page. Read-only feature; <c>Enabled=false</c> removes the endpoints.</summary>
public sealed class SupportOptions
{
    public const string SectionName = "Support";
    public bool Enabled { get; set; } = true;
    /// <summary>A task not finished and not changed for this long counts as stuck.</summary>
    public int StuckMinutes { get; set; } = 30;
    /// <summary>Window of the "recent errors" check on the system log.</summary>
    public int RecentErrorMinutes { get; set; } = 15;
    /// <summary>Battery percentage under which an AMR is reported.</summary>
    public int LowBatteryPercent { get; set; } = 20;
}

public static class SupportSeverity
{
    public const string Ok = "Ok", Warning = "Warning", Error = "Error";
}

/// <summary>Stable problem identifiers. The UI maps each to an advice entry; they are never translated.</summary>
public static class SupportCodes
{
    public const string DbDown = "SUP_DB_DOWN";
    public const string SchedulerStale = "SUP_SCHEDULER_STALE";
    public const string RcsNotConnected = "SUP_RCS_NOT_CONNECTED";
    public const string RcsFleetDisconnected = "SUP_RCS_FLEET_DISCONNECTED";
    public const string RcsFleetStale = "SUP_RCS_FLEET_STALE";
    public const string PlcDisconnected = "SUP_PLC_DISCONNECTED";
    public const string PlcNeedsConfig = "SUP_PLC_NEEDS_CONFIG";
    public const string PlcDisabled = "SUP_PLC_DISABLED";
    public const string PlcHeartbeat = "SUP_PLC_HEARTBEAT";
    public const string AmrLowBattery = "SUP_AMR_LOW_BATTERY";
    public const string TaskStuck = "SUP_TASK_STUCK";
    public const string TaskFailed = "SUP_TASK_FAILED";
    public const string Reconcile = "SUP_RECONCILE";
    public const string StationHeld = "SUP_STATION_HELD";   // CR-140
    public const string OrderOrphan = "SUP_ORDER_ORPHAN";   // CR-140
    public const string BufferMismatch = "SUP_BUFFER_MISMATCH";   // CR-142
    public const string RecentErrors = "SUP_RECENT_ERRORS";
}

/// <summary>CR-140: one station held by a transaction (State, age) or one waiting order whose station no longer asks (State = the order state). OrderRef = the first 8 characters of the order id.</summary>
public sealed record SupportItem(string Station, string State, int AgeMinutes, string OrderRef);

public sealed record SupportPlc(string PlcId, string State, string? LastErrorCode, string? HeartbeatState, int MissingParameters);

/// <summary>What the collector read, with nothing sensitive: no addresses, no messages from the PLC or RCS, no stack traces.</summary>
public sealed record SupportSnapshot(
    DateTimeOffset Now, bool DbConnected, bool SchedulerStale, string? SchedulerError, string ExecutionMode,
    bool RcsDispatchAllowed, string? RcsDispatchCode,
    string FleetConnection, bool FleetSimulated, int FleetCount, int FleetFresh, string? FleetErrorCode,
    IReadOnlyList<SupportPlc> Plcs, IReadOnlyList<(string RobotCode, int Battery)> LowBatteryAmrs,
    int StuckTasks, int FailedTasks24h, int ReconcileTasks, int RecentErrors, string? TopErrorCode, int StuckMinutes, int RecentErrorMinutes,
    IReadOnlyList<SupportItem>? HeldStations = null, IReadOnlyList<SupportItem>? OrphanOrders = null,   // CR-140
    IReadOnlyList<SupportItem>? BufferMismatches = null);   // CR-142

/// <param name="Code">The problem code (SUP_*).</param>
/// <param name="Subject">What it is about (a PLC, an AMR, "RCS", "Hệ thống"...); stable text, no secrets.</param>
/// <param name="Evidence">The values the verdict is based on (key, value).</param>
public sealed record SupportFinding(string Code, string Severity, string Area, string? Subject, IReadOnlyDictionary<string, string> Evidence);

public sealed record SupportCheck(string Area, string Title, string Status, int Findings);

public sealed record SupportReport(DateTimeOffset At, string Overall, IReadOnlyList<SupportCheck> Checks, IReadOnlyList<SupportFinding> Findings);

/// <summary>Pure rules: the snapshot in, the findings out. A conclusion always carries its evidence; missing data is reported as "not determined", never guessed.</summary>
public static class SupportEvaluator
{
    private static Dictionary<string, string> Ev(params (string, string)[] kv) => kv.ToDictionary(x => x.Item1, x => x.Item2);

    public static SupportReport Evaluate(SupportSnapshot s)
    {
        var f = new List<SupportFinding>();
        var checks = new List<SupportCheck>();
        void Check(string area, string title, Action body)
        {
            var before = f.Count;
            body();
            var mine = f.Skip(before).ToList();
            checks.Add(new SupportCheck(area, title, mine.Count == 0 ? SupportSeverity.Ok : mine.Any(x => x.Severity == SupportSeverity.Error) ? SupportSeverity.Error : SupportSeverity.Warning, mine.Count));
        }

        Check("System", "Cơ sở dữ liệu và bộ lập lịch", () =>
        {
            if (!s.DbConnected) f.Add(new(SupportCodes.DbDown, SupportSeverity.Error, "System", "Cơ sở dữ liệu", Ev(("connected", "false"))));
            if (s.SchedulerStale || s.SchedulerError is not null)
                f.Add(new(SupportCodes.SchedulerStale, SupportSeverity.Error, "System", "Bộ lập lịch", Ev(("stale", s.SchedulerStale.ToString().ToLowerInvariant()), ("hasError", (s.SchedulerError is not null).ToString().ToLowerInvariant()))));
        });

        Check("Rcs", "Kết nối RCS", () =>
        {
            if (!s.RcsDispatchAllowed)
                f.Add(new(SupportCodes.RcsNotConnected, SupportSeverity.Error, "Rcs", "RCS", Ev(("mode", s.ExecutionMode), ("code", s.RcsDispatchCode ?? "?"))));
            if (s.FleetConnection == "Disconnected")
                f.Add(new(SupportCodes.RcsFleetDisconnected, SupportSeverity.Error, "Rcs", "Danh sách AMR từ RCS", Ev(("connection", s.FleetConnection), ("errorCode", s.FleetErrorCode ?? "?"))));
            else if (s.FleetConnection == "Connected" && s.FleetCount > 0 && s.FleetFresh == 0)
                f.Add(new(SupportCodes.RcsFleetStale, SupportSeverity.Warning, "Rcs", "Danh sách AMR từ RCS", Ev(("amrs", s.FleetCount.ToString()), ("fresh", "0"))));
        });

        Check("Plc", "Kết nối PLC", () =>
        {
            foreach (var p in s.Plcs)
            {
                switch (p.State)
                {
                    case "Connected": break;
                    case "NeedsConfiguration":
                        f.Add(new(SupportCodes.PlcNeedsConfig, SupportSeverity.Warning, "Plc", p.PlcId, Ev(("state", p.State), ("missing", p.MissingParameters.ToString())))); break;
                    case "Disabled":
                        f.Add(new(SupportCodes.PlcDisabled, SupportSeverity.Warning, "Plc", p.PlcId, Ev(("state", p.State)))); break;
                    default:
                        f.Add(new(SupportCodes.PlcDisconnected, SupportSeverity.Error, "Plc", p.PlcId, Ev(("state", p.State), ("errorCode", p.LastErrorCode ?? "chưa có")))); break;
                }
                if (p.State == "Connected" && p.HeartbeatState is "Failing" or "Blocked")
                    f.Add(new(SupportCodes.PlcHeartbeat, SupportSeverity.Warning, "Plc", p.PlcId, Ev(("heartbeat", p.HeartbeatState!))));
            }
        });

        Check("Agv", "AMR", () =>
        {
            foreach (var a in s.LowBatteryAmrs)
                f.Add(new(SupportCodes.AmrLowBattery, SupportSeverity.Warning, "Agv", a.RobotCode, Ev(("battery", a.Battery + "%"))));
        });

        Check("Task", "Nhiệm vụ và yêu cầu", () =>
        {
            if (s.StuckTasks > 0) f.Add(new(SupportCodes.TaskStuck, SupportSeverity.Warning, "Task", "Nhiệm vụ", Ev(("count", s.StuckTasks.ToString()), ("minutes", s.StuckMinutes.ToString()))));
            if (s.FailedTasks24h > 0) f.Add(new(SupportCodes.TaskFailed, SupportSeverity.Warning, "Task", "Nhiệm vụ", Ev(("count24h", s.FailedTasks24h.ToString()))));
            // CR-140: a station kept by an unfinished transaction for too long, and a waiting order whose station has stopped asking. Both are only reported: nothing is cancelled or released here.
            foreach (var h in (s.HeldStations ?? []).Take(8))
                f.Add(new(SupportCodes.StationHeld, SupportSeverity.Warning, "Task", h.Station, Ev(("state", h.State), ("minutes", h.AgeMinutes.ToString()), ("order", h.OrderRef))));
            foreach (var o in (s.OrphanOrders ?? []).Take(8))
                f.Add(new(SupportCodes.OrderOrphan, SupportSeverity.Warning, "Task", o.Station, Ev(("state", o.State), ("minutes", o.AgeMinutes.ToString()), ("order", o.OrderRef))));
        });

        Check("Inventory", "Tồn kho cần đối soát", () =>
        {
            if (s.ReconcileTasks > 0) f.Add(new(SupportCodes.Reconcile, SupportSeverity.Error, "Inventory", "Đối soát", Ev(("count", s.ReconcileTasks.ToString()))));
            // CR-142: a Buffer whose rack sensor and stock disagree for longer than the stable time. Only reported: the stock is never changed here.
            foreach (var b in (s.BufferMismatches ?? []).Take(8))
                f.Add(new(SupportCodes.BufferMismatch, SupportSeverity.Warning, "Inventory", b.Station, Ev(("state", b.State), ("minutes", b.AgeMinutes.ToString()))));
        });

        Check("Log", "Lỗi gần đây trong nhật ký hệ thống", () =>
        {
            if (s.RecentErrors > 0) f.Add(new(SupportCodes.RecentErrors, SupportSeverity.Warning, "Log", "Nhật ký hệ thống", Ev(("count", s.RecentErrors.ToString()), ("minutes", s.RecentErrorMinutes.ToString()), ("topCode", s.TopErrorCode ?? "?"))));
        });

        var overall = f.Any(x => x.Severity == SupportSeverity.Error) ? SupportSeverity.Error : f.Count > 0 ? SupportSeverity.Warning : SupportSeverity.Ok;
        return new SupportReport(s.Now, overall, checks, f);
    }
}
