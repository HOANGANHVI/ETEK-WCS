using WCS.Application.History;

namespace WCS.Api.Api;

public sealed record ArchiveRequest(string? Reason);
public sealed record HistorySettingsRequest(int AutoArchiveDays);

/// <summary>
/// CR-114 (Admin only): moves a FINISHED task or transport order to the history and back, and sets the automatic clean-up. Nothing is deleted; the lists read the history with
/// <c>?archived=true</c>. Never touches a rack, a location, the PLC or the RCS. A repeat changes nothing (<c>changed</c> = false).
/// </summary>
internal static class HistoryEndpoints
{
    public static void MapHistoryApi(this WebApplication app)
    {
        var g = app.MapGroup("/api").WithTags("History").RequireAuthorization(AuthSetup.AdminPolicy);
        g.MapPost("tasks/{id:guid}/archive", async (HttpContext c, Guid id, ArchiveRequest? r, HistoryArchiveService s, CancellationToken ct) =>
            ApiResults.Ok(c, await Audited.RunAsync(c, "TASK_ARCHIVE", "Task", id.ToString(), null,
                () => s.ArchiveTaskAsync(id, c.Actor().Username, r?.Reason, ct), x => new { x.Changed, x.ArchivedAt }, r?.Reason)));
        g.MapPost("tasks/{id:guid}/restore", async (HttpContext c, Guid id, HistoryArchiveService s, CancellationToken ct) =>
            ApiResults.Ok(c, await Audited.RunAsync(c, "TASK_RESTORE", "Task", id.ToString(), null, () => s.RestoreTaskAsync(id, ct), x => new { x.Changed })));
        g.MapPost("routing/orders/{id:guid}/archive", async (HttpContext c, Guid id, ArchiveRequest? r, HistoryArchiveService s, CancellationToken ct) =>
            ApiResults.Ok(c, await Audited.RunAsync(c, "ORDER_ARCHIVE", "Order", id.ToString(), null,
                () => s.ArchiveOrderAsync(id, c.Actor().Username, r?.Reason, ct), x => new { x.Changed, x.ArchivedAt }, r?.Reason)));
        g.MapPost("routing/orders/{id:guid}/restore", async (HttpContext c, Guid id, HistoryArchiveService s, CancellationToken ct) =>
            ApiResults.Ok(c, await Audited.RunAsync(c, "ORDER_RESTORE", "Order", id.ToString(), null, () => s.RestoreOrderAsync(id, ct), x => new { x.Changed })));
        g.MapGet("history/settings", async (HttpContext c, HistoryArchiveService s, CancellationToken ct) => ApiResults.Ok(c, await s.GetSettingsAsync(ct)));
        g.MapPut("history/settings", async (HttpContext c, HistorySettingsRequest r, HistoryArchiveService s, CancellationToken ct) =>
            ApiResults.Ok(c, await Audited.RunAsync(c, "HISTORY_SETTINGS_SAVE", "History", null, null,
                () => s.SaveSettingsAsync(r.AutoArchiveDays, c.Actor().Username, ct), x => new { x.AutoArchiveDays })));
    }
}
