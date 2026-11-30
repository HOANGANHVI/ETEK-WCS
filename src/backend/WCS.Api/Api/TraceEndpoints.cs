using WCS.Application.Abstractions;
using WCS.Application.Common;

namespace WCS.Api.Api;

/// <summary>
/// CR-080: the execution timeline of a transport order or task (any signed-in user) and its raw data and search (Admin only: payloads, PLC frames and addresses). Read only.
/// </summary>
public static class TraceEndpoints
{
    public static void MapTraceApi(this WebApplication app)
    {
        var g = app.MapGroup("/api/trace").WithTags("Trace").RequireAuthorization();
        g.MapGet("orders/{id:guid}", async (HttpContext c, Guid id, DateTimeOffset? from, DateTimeOffset? to, ITraceQuery q, CancellationToken ct) =>
            await q.ForOrderAsync(id, from, to, ct) is { } t ? ApiResults.Ok(c, Visible(c, t)) : throw AppException.NotFound("ORDER_NOT_FOUND", "Transport Task not found."));
        g.MapGet("tasks/{id:guid}", async (HttpContext c, Guid id, DateTimeOffset? from, DateTimeOffset? to, ITraceQuery q, CancellationToken ct) =>
            await q.ForTaskAsync(id, from, to, ct) is { } t ? ApiResults.Ok(c, Visible(c, t)) : throw AppException.NotFound("TASK_NOT_FOUND", "Task not found."));
        g.MapGet("detail", async (HttpContext c, string id, ITraceQuery q, CancellationToken ct) =>
            await q.DetailAsync(id, ct) is { } d ? ApiResults.Ok(c, d) : throw AppException.NotFound("TRACE_EVENT_NOT_FOUND", "Trace event not found.")).RequireAuthorization(AuthSetup.AdminPolicy);
        g.MapGet("search", async (HttpContext c, string q, ITraceQuery trace, CancellationToken ct) => ApiResults.Ok(c, await trace.SearchAsync(q, ct))).RequireAuthorization(AuthSetup.AdminPolicy);
    }

    /// <summary>A non-Admin sees that a PLC, frame, audit or log line happened, without its text (it can name addresses or other technical data).</summary>
    private static Timeline Visible(HttpContext c, Timeline t) => c.Actor().IsAdmin ? t : t with
    {
        Events = t.Events.Where(e => !e.Id.StartsWith("frame:", StringComparison.Ordinal) && !e.Id.StartsWith("audit:", StringComparison.Ordinal) && !e.Id.StartsWith("log:", StringComparison.Ordinal))
            .Select(e => e.Id.StartsWith("plc:", StringComparison.Ordinal) || e.Id.StartsWith("rcs:", StringComparison.Ordinal) ? e with { Summary = "" } : e).ToList(),
    };
}
