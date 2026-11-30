using WCS.Application.RcsTrips;

namespace WCS.Api.Api;

public sealed record TripStartRequest(Guid TemplateId, bool ConfirmRealRcs, string Reason);
public sealed record TripReasonRequest(string Reason);
public sealed record TripTaskIdRequest(string TaskId, string Reason);
public sealed record TripApproveRequest(List<int> TickedChecks, bool AcceptNoCallback);
public sealed record TripCloseRequest(bool Passed, string Note);

/// <summary>CR-082 (Admin only): hand-driven RCS test trips. Start, approve, resend and cancel send ONE request each to the REAL RCS saved in the UI.</summary>
internal static class RcsTripEndpoints
{
    public static void MapRcsTripApi(this WebApplication app)
    {
        var g = app.MapGroup("/api/rcs-trips").WithTags("RcsTrips").RequireAuthorization(AuthSetup.AdminPolicy);
        g.MapGet("templates", async (HttpContext c, RcsTripService s, CancellationToken ct) => ApiResults.Ok(c, await s.TemplatesAsync(c.Actor(), ct)));
        g.MapPut("templates", async (HttpContext c, TripTemplateInput r, RcsTripService s, CancellationToken ct) => ApiResults.Ok(c, await s.SaveTemplateAsync(c.Actor(), r, ct)));
        g.MapDelete("templates/{id:guid}", async (HttpContext c, Guid id, RcsTripService s, CancellationToken ct) => { await s.DeleteTemplateAsync(c.Actor(), id, ct); return ApiResults.Ok(c, true); });

        g.MapGet("", async (HttpContext c, RcsTripService s, CancellationToken ct) => ApiResults.Ok(c, await s.TripsAsync(c.Actor(), ct)));
        // CR-082: everything needed to analyse a test on another machine, as one file (secrets masked; contains internal addresses)
        g.MapGet("log", async (HttpContext c, int? hours, WCS.Infrastructure.Diagnostics.RcsTripLogExport export, WCS.Application.Auth.IAuditLog audit, CancellationToken ct) =>
        {
            var (content, name) = await export.BuildAsync(hours ?? 24, ct);
            var actor = c.Actor();
            await audit.WriteAsync(new WCS.Application.Auth.AuditRecord("RCS_TRIP_LOG_EXPORT", actor.Username, actor.Role.ToString(), "RcsTrip", null, WCS.Domain.Users.AuditResult.Success, $"{hours ?? 24} h, {content.Length} bytes", IpAddress: actor.IpAddress), ct);
            return Results.File(content, "application/json", name);
        });
        g.MapGet("{id:guid}", async (HttpContext c, Guid id, RcsTripService s, CancellationToken ct) => ApiResults.Ok(c, await s.GetAsync(c.Actor(), id, ct)));
        g.MapPost("", async (HttpContext c, TripStartRequest r, RcsTripService s, CancellationToken ct) => ApiResults.Ok(c, await s.StartAsync(c.Actor(), r.TemplateId, r.ConfirmRealRcs, r.Reason, ct)));
        g.MapPost("{id:guid}/resend-create", async (HttpContext c, Guid id, TripReasonRequest r, RcsTripService s, CancellationToken ct) => ApiResults.Ok(c, await s.ResendCreateAsync(c.Actor(), id, r.Reason, ct)));
        g.MapPost("{id:guid}/task-id", async (HttpContext c, Guid id, TripTaskIdRequest r, RcsTripService s, CancellationToken ct) => ApiResults.Ok(c, await s.AdoptTaskIdAsync(c.Actor(), id, r.TaskId, r.Reason, ct)));
        g.MapPost("{id:guid}/steps/{stepId:guid}/approve", async (HttpContext c, Guid id, Guid stepId, TripApproveRequest r, RcsTripService s, CancellationToken ct) => ApiResults.Ok(c, await s.ApproveAsync(c.Actor(), id, stepId, r.TickedChecks, r.AcceptNoCallback, ct)));
        g.MapPost("{id:guid}/steps/{stepId:guid}/resend", async (HttpContext c, Guid id, Guid stepId, TripReasonRequest r, RcsTripService s, CancellationToken ct) => ApiResults.Ok(c, await s.ResendStepAsync(c.Actor(), id, stepId, r.Reason, ct)));
        g.MapPost("{id:guid}/steps/{stepId:guid}/confirm", async (HttpContext c, Guid id, Guid stepId, TripReasonRequest r, RcsTripService s, CancellationToken ct) => ApiResults.Ok(c, await s.ConfirmStepAsync(c.Actor(), id, stepId, r.Reason, ct)));
        g.MapPost("{id:guid}/status", async (HttpContext c, Guid id, RcsTripService s, CancellationToken ct) => ApiResults.Ok(c, await s.QueryStatusAsync(c.Actor(), id, ct)));
        g.MapPost("{id:guid}/cancel-task", async (HttpContext c, Guid id, TripReasonRequest r, RcsTripService s, CancellationToken ct) => ApiResults.Ok(c, await s.CancelTaskAsync(c.Actor(), id, r.Reason, ct)));
        g.MapPost("{id:guid}/close", async (HttpContext c, Guid id, TripCloseRequest r, RcsTripService s, CancellationToken ct) => ApiResults.Ok(c, await s.CloseAsync(c.Actor(), id, r.Passed, r.Note, ct)));
    }
}
