using System.Text.Json;
using Microsoft.Extensions.Logging;
using WCS.Application.Abstractions;
using WCS.Application.Auth;
using WCS.Application.Common;
using WCS.Application.Routing;
using WCS.Application.RuntimeSettings;
using WCS.Domain.Config;
using WCS.Domain.Users;

namespace WCS.Application.History;

/// <summary>CR-114: the automatic clean-up. <see cref="AutoArchiveDays"/> = 0: off (the default).</summary>
public sealed record HistorySettingsDto(int AutoArchiveDays, DateTimeOffset? UpdatedAt, string? UpdatedBy);

/// <summary>CR-114: the result of moving one item to the history or back. <see cref="Changed"/> = false: it already was there (a repeat changes nothing).</summary>
public sealed record HistoryChangeDto(string Kind, Guid Id, bool Changed, DateTimeOffset? ArchivedAt);

/// <summary>
/// CR-114: moves FINISHED tasks and transport orders to the history and back. Nothing is deleted: the item keeps every record, its detail stays readable by id, and the lists
/// (and the figures computed from them) simply leave it out. Only a finished item that needs no reconciliation and holds no rack can go (the domain decides). Never touches
/// a rack, a location, the PLC or the RCS.
/// </summary>
public sealed class HistoryArchiveService(IUnitOfWork uow, ITransportTaskRepository tasks, IRoutingRepository routing, IRuntimeSettingsRepository settings,
    IWcsNotifier notifier, IAuditLog audit, IClock clock, ILogger<HistoryArchiveService> logger)
{
    public const string SettingsKind = "History";
    public const int MaxDays = 3650;
    /// <summary>How many items one automatic pass moves at most (per kind), so a first run on a large database stays short.</summary>
    public const int BatchSize = 200;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private sealed record Stored(int AutoArchiveDays);

    public async Task<HistoryChangeDto> ArchiveTaskAsync(Guid id, string actor, string? reason, CancellationToken ct = default)
    {
        var result = await uow.ExecuteAsync(async t =>
        {
            var task = await tasks.GetAsync(id, t) ?? throw AppException.NotFound("TASK_NOT_FOUND", "Task not found.");
            var changed = task.Archive(actor, Reason(reason), clock.UtcNow);
            return new HistoryChangeDto("Task", task.Id, changed, task.ArchivedAt);
        }, ct);
        if (result.Changed) await notifier.PublishAsync([new WcsEvent("TaskStateChanged", new { id, archived = true })], ct);
        return result;
    }

    public async Task<HistoryChangeDto> RestoreTaskAsync(Guid id, CancellationToken ct = default)
    {
        var result = await uow.ExecuteAsync(async t =>
        {
            var task = await tasks.GetAsync(id, t) ?? throw AppException.NotFound("TASK_NOT_FOUND", "Task not found.");
            return new HistoryChangeDto("Task", task.Id, task.Restore(), task.ArchivedAt);
        }, ct);
        if (result.Changed) await notifier.PublishAsync([new WcsEvent("TaskStateChanged", new { id, archived = false })], ct);
        return result;
    }

    public async Task<HistoryChangeDto> ArchiveOrderAsync(Guid id, string actor, string? reason, CancellationToken ct = default)
    {
        var result = await uow.ExecuteAsync(async t =>
        {
            var order = await routing.GetOrderAsync(id, t) ?? throw AppException.NotFound("ORDER_NOT_FOUND", "Transport order not found.");
            var changed = order.Archive(actor, Reason(reason), clock.UtcNow);
            return new HistoryChangeDto("Order", order.Id, changed, order.ArchivedAt);
        }, ct);
        if (result.Changed) await notifier.PublishAsync([new WcsEvent("OrderChanged", new { id, archived = true })], ct);
        return result;
    }

    public async Task<HistoryChangeDto> RestoreOrderAsync(Guid id, CancellationToken ct = default)
    {
        var result = await uow.ExecuteAsync(async t =>
        {
            var order = await routing.GetOrderAsync(id, t) ?? throw AppException.NotFound("ORDER_NOT_FOUND", "Transport order not found.");
            return new HistoryChangeDto("Order", order.Id, order.Restore(), order.ArchivedAt);
        }, ct);
        if (result.Changed) await notifier.PublishAsync([new WcsEvent("OrderChanged", new { id, archived = false })], ct);
        return result;
    }

    // ------------------------------------------------------------------ automatic clean-up

    public async Task<HistorySettingsDto> GetSettingsAsync(CancellationToken ct = default)
    {
        var row = await uow.ExecuteAsync(t => settings.GetAsync(SettingsKind, t), ct);
        return row is null ? new HistorySettingsDto(0, null, null) : new HistorySettingsDto(Read(row), row.UpdatedAt, row.UpdatedBy);
    }

    public async Task<HistorySettingsDto> SaveSettingsAsync(int autoArchiveDays, string actor, CancellationToken ct = default)
    {
        if (autoArchiveDays < 0 || autoArchiveDays > MaxDays)
            throw AppException.Validation("HISTORY_DAYS_INVALID", $"The number of days must be between 0 (off) and {MaxDays}.");
        await uow.ExecuteAsync(async t =>
        {
            var row = await settings.GetAsync(SettingsKind, t);
            if (row is null) { row = new RuntimeSetting(SettingsKind); settings.Add(row); }
            row.Save(JsonSerializer.Serialize(new Stored(autoArchiveDays), Json), null, actor, clock.UtcNow);
            return 0;
        }, ct);
        return await GetSettingsAsync(ct);
    }

    /// <summary>
    /// One pass of the automatic clean-up: finished items whose end is older than the configured number of days go to the history. Off (0 days): nothing happens.
    /// An item the domain refuses (reconciliation, a held rack, an unfinished leg) is left in the lists. Returns how many items were moved.
    /// </summary>
    public async Task<int> AutoArchiveAsync(CancellationToken ct = default)
    {
        var days = (await GetSettingsAsync(ct)).AutoArchiveDays;
        if (days <= 0) return 0;
        var now = clock.UtcNow;
        var before = now.AddDays(-days);
        var reason = $"AUTO_{days}D";
        var (taskCount, orderCount) = await uow.ExecuteAsync(async t =>
        {
            int nt = 0, no = 0;
            foreach (var task in await tasks.ListArchiveCandidatesAsync(before, BatchSize, t))
                if (task.CanArchive && task.Archive("system", reason, now)) nt++;
            foreach (var order in await routing.ListOrderArchiveCandidatesAsync(before, BatchSize, t))
                if (order.CanArchive && order.Archive("system", reason, now)) no++;
            return (nt, no);
        }, ct);
        if (taskCount + orderCount == 0) return 0;
        logger.LogInformation("History clean-up: {Tasks} task(s) and {Orders} order(s) finished more than {Days} day(s) ago were moved to the history", taskCount, orderCount, days);
        await audit.WriteAsync(new AuditRecord("HISTORY_AUTO_ARCHIVE", "system", null, "History", null, AuditResult.Success,
            $"tasks={taskCount}, orders={orderCount}, days={days}"), ct);
        var events = new List<WcsEvent>();
        if (taskCount > 0) events.Add(new WcsEvent("TaskStateChanged", new { archived = taskCount }));
        if (orderCount > 0) events.Add(new WcsEvent("OrderChanged", new { archived = orderCount }));
        await notifier.PublishAsync(events, ct);
        return taskCount + orderCount;
    }

    private static int Read(RuntimeSetting row)
    {
        try { return Math.Clamp(JsonSerializer.Deserialize<Stored>(row.SettingsJson, Json)?.AutoArchiveDays ?? 0, 0, MaxDays); }
        catch (JsonException) { return 0; }
    }

    private static string? Reason(string? reason)
    {
        if (string.IsNullOrWhiteSpace(reason)) return null;
        var r = reason.Trim();
        if (r.Length > 500) throw AppException.Validation("HISTORY_REASON_TOO_LONG", "The reason is at most 500 characters.");
        return r;
    }
}
