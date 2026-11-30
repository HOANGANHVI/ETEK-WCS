using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Diagnostics;
using WCS.Application.Abstractions;
using WCS.Application.Diagnostics;
using WCS.Domain.Inventory;
using WCS.Domain.Logging;
using WCS.Domain.Rcs;
using WCS.Domain.Routing;
using WCS.Domain.Tasks;

namespace WCS.Infrastructure.Persistence;

/// <summary>
/// CR-080: adds one <see cref="DataChange"/> per changed business record to the same SaveChanges (and so the same transaction). It reads the change tracker only; it changes no business value.
/// Bulk statements that bypass the change tracker are not seen. Timestamps and concurrency tokens alone are not a change.
/// </summary>
public sealed class DataChangeInterceptor(IClock clock) : SaveChangesInterceptor
{
    private static readonly HashSet<string> Traced = ["TransportOrder", "TransportLeg", "TransportTask", "Rack", "Reservation", "StationTransaction", "Agv", "RcsTaskSession", "RcsContinueRequest"];
    private static readonly HashSet<string> Noise = ["UpdatedAt", "Version", "StateEnteredAt", "AssignmentCheckedAt", "RcsLastAttemptAt", "StatusCheckedAt"];
    private static readonly string[] StatusFields = ["State", "Status"];
    private static readonly string[] ReasonFields = ["StateReason", "ReconciliationReason", "FailureReason", "SuspendedReason", "BlockReason", "ResolutionNote", "DispatchHoldReason", "Note"];
    private static readonly JsonSerializerOptions Json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public override InterceptionResult<int> SavingChanges(DbContextEventData e, InterceptionResult<int> result) { Capture(e.Context); return result; }

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData e, InterceptionResult<int> result, CancellationToken ct = default)
    {
        Capture(e.Context);
        return ValueTask.FromResult(result);
    }

    private void Capture(DbContext? db)
    {
        if (db is not WcsDbContext) return;
        db.ChangeTracker.DetectChanges();
        // rows added by an earlier attempt of this same save are replaced, never duplicated
        foreach (var stale in db.ChangeTracker.Entries<DataChange>().Where(x => x.State == EntityState.Added).ToList()) stale.State = EntityState.Detached;
        var entries = db.ChangeTracker.Entries().Where(x => x.State is EntityState.Added or EntityState.Modified or EntityState.Deleted && Traced.Contains(x.Metadata.ClrType.Name)).ToList();
        if (entries.Count == 0) return;

        var owners = entries.Select(x => OwnerOf(x.Entity)).Where(x => x is not null).Distinct().ToList();
        var rackOwners = db.ChangeTracker.Entries().Where(x => x.State is EntityState.Added or EntityState.Modified)
            .Select(x => x.Entity switch { InventoryTransaction { RackId: { } r, TaskId: { } t } => (r, t), Reservation { RackId: { } r } res => (r, res.TaskId), _ => ((Guid, Guid)?)null })
            .Where(x => x is not null).Select(x => x!.Value).GroupBy(x => x.Item1).ToDictionary(g => g.Key, g => g.First().Item2);
        var now = clock.UtcNow;
        var (source, actor) = TraceOrigin.Value;
        var correlation = DiagnosticContext.CorrelationId;

        var rows = new List<DataChange>();
        foreach (var entry in entries)
        {
            var key = entry.Metadata.FindPrimaryKey()?.Properties is [var id] ? entry.Property(id.Name).CurrentValue : null;
            if (key is not Guid entityId) continue;
            var changes = new List<object>(); var statusChanged = false; string? reason = null;
            foreach (var p in entry.Properties)
            {
                var name = p.Metadata.Name;
                if (Noise.Contains(name) || p.Metadata.IsPrimaryKey()) continue;
                var before = entry.State == EntityState.Added ? null : Text(p.OriginalValue);
                var after = entry.State == EntityState.Deleted ? null : Text(p.CurrentValue);
                if (before == after) continue;
                changes.Add(new { field = name, before, after });
                if (StatusFields.Contains(name)) statusChanged = true;
                if (after is not null && ReasonFields.Contains(name)) reason ??= after;
            }
            if (changes.Count == 0) continue;
            var type = entry.Metadata.ClrType.Name;
            var owner = OwnerOf(entry.Entity) ?? (entry.Entity is Rack ? rackOwners.TryGetValue(entityId, out var o) ? o : owners.Count == 1 ? owners[0] : null : owners.Count == 1 ? owners[0] : null);
            var kind = entry.State switch { EntityState.Added => "Created", EntityState.Deleted => "Deleted", _ => statusChanged ? "StatusChanged" : "Updated" };
            rows.Add(DataChange.Create(now, type, entityId, owner, kind, JsonSerializer.Serialize(changes, Json), source, actor, reason, correlation));
        }
        if (rows.Count > 0) db.Set<DataChange>().AddRange(rows);
    }

    private static Guid? OwnerOf(object entity) => entity switch
    {
        TransportOrder o => o.Id, TransportLeg l => l.OrderId, TransportTask t => t.Id, Reservation r => r.TaskId, StationTransaction s => s.OrderId ?? s.LegId,
        RcsTaskSession s => s.OwnerId, _ => null,
    };

    private static string? Text(object? value) => value switch
    {
        null => null,
        string s => s.Length > 300 ? s[..300] + "…" : s,
        DateTimeOffset d => d.ToString("O", CultureInfo.InvariantCulture),
        Enum e => e.ToString(),
        bool b => b ? "true" : "false",
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString(),
    };
}
