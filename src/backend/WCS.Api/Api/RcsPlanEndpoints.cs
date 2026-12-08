using WCS.Application.Routing;
using WCS.Domain.Routing;

namespace WCS.Api.Api;

public sealed record SaveRcsPlanRequest(bool Enabled, RcsPlanDefinition Plan);
public sealed record RcsPlanManualRequest(string Reason);
public sealed record LocationEnabledRequest(bool Enabled);
/// <summary>CR-145: Role = CncStation, AutoQcStation or null (not declared).</summary>
public sealed record LocationDisplayRoleRequest(WCS.Domain.Common.StationRole? Role);

/// <summary>CR-083 (Admin only): the RCS plan of a process, the progress of a planned leg and the manual records of an arrival / departure that no callback reported. Nothing here sends a continueTask.</summary>
internal static class RcsPlanEndpoints
{
    public static void MapRcsPlanApi(this WebApplication app)
    {
        // CR-127: the station board of the operations page and its one button, for an Operator or an Admin
        var board = app.MapGroup("/api/operations/stations").WithTags("RcsPlans").RequireAuthorization(AuthSetup.OperationsPolicy);
        board.MapGet("", async (HttpContext c, RcsPlanHandshake s, CancellationToken ct) => ApiResults.Ok(c, await s.StationBoardAsync(ct)));
        board.MapPost("{station}/clear", async (HttpContext c, string station, RcsPlanManualRequest r, RcsPlanHandshake s, CancellationToken ct) =>
            ApiResults.Ok(c, await Audited.RunAsync(c, "STATION_CLEAR", "PlcStation", station, r.Reason,
                () => s.ClearStationAsync(c.Actor(), station, r.Reason, ct), x => new { x?.State, x?.Stage })));

        var g = app.MapGroup("/api/rcs-plans").WithTags("RcsPlans").RequireAuthorization(AuthSetup.AdminPolicy);
        g.MapGet("", async (HttpContext c, RcsPlanService s, CancellationToken ct) => ApiResults.Ok(c, await s.ListAsync(ct)));
        // CR-086: what WCS last read from the physical PLC and what it wrote (or, in shadow, would have written)
        g.MapGet("plc", async (HttpContext c, IRcsPlanRepository repo, RcsPlanService s, CancellationToken ct) => ApiResults.Ok(c, new
        {
            Pending = await s.PendingRequestsAsync(ct),   // CR-101
            Signals = (await repo.ListSignalsAsync(ct)).Select(x => new { x.Station, x.Signal, x.Value, x.ChangedAt, x.Handled, x.Note, x.OrderId }),
            Writes = (await repo.RecentWritesAsync(100, ct)).Select(x => new { x.Id, x.Station, x.Signal, x.Value, State = x.State.ToString(), x.Attempts, x.Detail, x.OrderId, x.CreatedAt, x.UpdatedAt }),
        }));
        // CR-097: the request value standing at a station is taken as a new one
        g.MapPost("plc/stations/{station}/accept", async (HttpContext c, string station, RcsPlanService s, CancellationToken ct) => { await s.AcceptRequestAgainAsync(c.Actor(), station, ct); return ApiResults.Ok(c, new { accepted = true }); });
        // CR-101: the Admin refuses to create the failed / cancelled order of a held request again
        g.MapPost("plc/stations/{station}/dismiss", async (HttpContext c, string station, RcsPlanService s, CancellationToken ct) => { await s.DismissRequestAsync(c.Actor(), station, ct); return ApiResults.Ok(c, new { dismissed = true }); });
        // CR-088: the configuration every process may use
        g.MapGet("common", async (HttpContext c, RcsPlanService s, CancellationToken ct) => ApiResults.Ok(c, await s.CommonAsync(ct)));
        g.MapPut("common", async (HttpContext c, SaveRcsPlanRequest r, RcsPlanService s, CancellationToken ct) => ApiResults.Ok(c, await s.SaveAsync(c.Actor(), RcsPlanDefinition.CommonCode, false, r.Plan, ct)));
        g.MapPut("{processCode}", async (HttpContext c, string processCode, SaveRcsPlanRequest r, RcsPlanService s, CancellationToken ct) => ApiResults.Ok(c, await s.SaveAsync(c.Actor(), processCode, r.Enabled, r.Plan, ct)));
        // CR-107: the steps an operator should look at (manual trigger, request lost, PLC fault / failure, waiting too long)
        g.MapGet("attention", async (HttpContext c, RcsPlanHandshake s, CancellationToken ct) => ApiResults.Ok(c, await s.AttentionAsync(ct)));
        g.MapGet("legs/{legId:guid}", async (HttpContext c, Guid legId, RcsPlanHandshake s, CancellationToken ct) => ApiResults.Ok(c, await s.ViewAsync(legId, ct)));
        g.MapPost("legs/{legId:guid}/{phase}/{action}", async (HttpContext c, Guid legId, string phase, string action, RcsPlanManualRequest r, RcsPlanHandshake s, CancellationToken ct) =>
        {
            if (!Enum.TryParse<LegPhase>(phase, true, out var p) || !Enum.IsDefined(p)) throw WCS.Application.Common.AppException.Validation("RCS_PLAN_ACTION_INVALID", "The phase is Pick or Drop.");
            return ApiResults.Ok(c, await s.ManualAsync(c.Actor(), legId, p, action.ToLowerInvariant(), r.Reason, ct));
        });
    }
}
