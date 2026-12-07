using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using WCS.Application.Abstractions;
using WCS.Application.Fleet;
using WCS.Application.Plc;
using WCS.Application.Support;
using WCS.Domain.Tasks;
using WCS.Infrastructure.Persistence;

namespace WCS.Api.Api;

/// <summary>
/// CR-139: operator support page. READ-ONLY: it reads the state the workers and the database already hold; it sends nothing to the RCS, a PLC or an AMR, writes nothing but one audit row,
/// and returns no address, message from a device or stack trace. Admin and Operator.
/// </summary>
public static class SupportEndpoints
{
    public static void MapSupportApi(this RouteGroupBuilder api)
    {
        var g = api.MapGroup("/support").WithTags("Support").RequireAuthorization(AuthSetup.OperationsPolicy);
        g.AddEndpointFilter(async (ctx, next) => ctx.HttpContext.RequestServices.GetRequiredService<IOptions<SupportOptions>>().Value.Enabled ? await next(ctx) : Results.NotFound());

        // area: optional filter (Rcs, Plc, ...) when the operator picked a symptom; the whole check is still read-only.
        g.MapPost("diagnose", async (HttpContext c, string? area, WcsDbContext db, ISchedulerStatus scheduler, IPlcRuntime plcRuntime, FleetService fleet, IRcsDispatchGuard rcsGuard,
            IExecutionModeProvider mode, IOptions<SupportOptions> options, IOptions<SchedulerOptions> schedulerOptions, IClock clock, CancellationToken ct) =>
        {
            var o = options.Value;
            var now = clock.UtcNow;
            var dbOk = await db.Database.CanConnectAsync(ct);
            var guard = rcsGuard.Check();
            var fleetView = await fleet.GetAsync(false, ct);
            var plcs = plcRuntime.Workers(true).Select(w => new SupportPlc(w.PlcId, w.State, w.Diagnostics?.LastErrorCode, w.Heartbeat?.State, w.MissingParameters.Count)).ToList();
            var low = new List<(string, int)>();
            foreach (var a in fleetView.Amrs)
                if (int.TryParse(a.Battery?.Trim().TrimEnd('%'), out var b) && b >= 0 && b <= 100 && b < o.LowBatteryPercent) low.Add((a.RobotCode, b));

            int stuck = 0, failed = 0, reconcile = 0, errors = 0; string? top = null;
            IReadOnlyList<SupportItem> heldStations = [], orphanOrders = [], bufferMismatches = [];
            if (dbOk)
            {
                var stuckBefore = now.AddMinutes(-Math.Max(1, o.StuckMinutes));
                var terminal = new[] { TaskState.Completed, TaskState.Failed, TaskState.Cancelled };
                stuck = await db.Tasks.AsNoTracking().CountAsync(t => t.ArchivedAt == null && !terminal.Contains(t.State) && t.StateEnteredAt < stuckBefore, ct);
                failed = await db.Tasks.AsNoTracking().CountAsync(t => t.ArchivedAt == null && t.State == TaskState.Failed && t.UpdatedAt > now.AddHours(-24), ct);
                reconcile = await db.Tasks.AsNoTracking().CountAsync(t => t.ArchivedAt == null && t.RequiresReconciliation && !t.ReconciliationCompleted, ct);
                // CR-140: stations held by an unfinished transaction for too long, and waiting orders whose station has stopped asking (read only)
                var finalTx = new[] { WCS.Domain.Routing.StationTransactionState.Completed, WCS.Domain.Routing.StationTransactionState.Failed };
                var txBefore = now.AddMinutes(-Math.Max(1, o.StuckMinutes));
                var held = await db.StationTransactions.AsNoTracking().Where(x => !finalTx.Contains(x.State) && x.UpdatedAt < txBefore).OrderBy(x => x.UpdatedAt).Take(8).ToListAsync(ct);
                heldStations = held.Select(x => new SupportItem(x.LocationCode, x.State.ToString(), (int)(now - x.UpdatedAt).TotalMinutes, x.OrderId?.ToString("N")[..8] ?? "-")).ToList();
                var waiting = await db.TransportOrders.AsNoTracking().Where(x => x.State == WCS.Domain.Routing.OrderState.Waiting && x.LegCount == 0 && x.RequestKey.StartsWith("PLCREAL:") && x.StateEnteredAt < now.AddMinutes(-1))
                    .OrderBy(x => x.CreatedAt).Take(50).ToListAsync(ct);
                var stations = waiting.Select(x => x.RequestLocationCode).Distinct().ToList();
                var signals = await db.PlcSignalMemory.AsNoTracking().Where(x => x.Signal == "PLC_MissionRequest" && stations.Contains(x.Station)).ToListAsync(ct);
                var orphans = new List<SupportItem>();
                foreach (var w in waiting)
                {   // the order key ends with "-<1|2>": the value its station asked for. The station now shows another value for more than a minute: nobody asks for this order any more.
                    var cut = w.RequestKey.LastIndexOf('-');
                    if (cut < 0 || !int.TryParse(w.RequestKey[(cut + 1)..], out var kind) || kind is not (1 or 2)) continue;
                    if (signals.FirstOrDefault(x => x.Station == w.RequestLocationCode) is { } sig && sig.Value != kind && sig.ChangedAt < now.AddMinutes(-1))
                        orphans.Add(new SupportItem(w.RequestLocationCode, w.State.ToString(), (int)(now - w.CreatedAt).TotalMinutes, w.Id.ToString("N")[..8]));
                }
                orphanOrders = orphans.Take(8).ToList();
                bufferMismatches = (await db.BufferMismatches.AsNoTracking().Where(m => m.Status == WCS.Domain.Plc.BufferMismatchStatus.Open).OrderBy(m => m.DetectedAt).Take(8).ToListAsync(ct))
                    .Select(m => new SupportItem(m.LocationCode, (m.InventoryOccupied ? "StockRack" : "StockEmpty") + "/" + (m.SensorOccupied ? "SensorRack" : "SensorEmpty"), (int)(now - m.DetectedAt).TotalMinutes, "")).ToList();   // CR-142
                var since = now.AddMinutes(-Math.Max(1, o.RecentErrorMinutes));
                var recent = db.SystemLog.AsNoTracking().Where(l => l.OccurredAt > since && (l.Level == "Error" || l.Level == "Critical"));
                errors = await recent.CountAsync(ct);
                if (errors > 0)
                    top = await recent.Where(l => l.EventCode != null).GroupBy(l => l.EventCode!).OrderByDescending(x => x.Count()).Select(x => x.Key).FirstOrDefaultAsync(ct);
            }

            var snapshot = new SupportSnapshot(now, dbOk, scheduler.LastRunAt is null || now - scheduler.LastRunAt > TimeSpan.FromMilliseconds(Math.Max(10_000, schedulerOptions.Value.TickIntervalMs * 10)), scheduler.LastError, mode.Current.Mode.ToString(),
                guard.Allowed, guard.Code, fleetView.Connection, fleetView.SimulatedData, fleetView.Count, fleetView.FreshCount, fleetView.LastErrorCode,
                plcs, low, stuck, failed, reconcile, errors, top, o.StuckMinutes, o.RecentErrorMinutes, heldStations, orphanOrders, bufferMismatches);
            var report = SupportEvaluator.Evaluate(snapshot);
            var areas = (area ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (areas.Count > 0)
                report = report with { Checks = report.Checks.Where(x => areas.Contains(x.Area)).ToList(), Findings = report.Findings.Where(x => areas.Contains(x.Area)).ToList() };

            await Audited.WriteAsync(c, "SUPPORT_DIAGNOSE", "Support", string.IsNullOrWhiteSpace(area) ? "ALL" : area.Trim(), $"overall={report.Overall} findings={report.Findings.Count}");
            c.Response.Headers["Cache-Control"] = "no-store";
            return ApiResults.Ok(c, report);
        });
    }
}
