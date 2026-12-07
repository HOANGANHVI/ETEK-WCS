using Microsoft.EntityFrameworkCore;
using WCS.Application.Startup;
using WCS.Domain.Common;
using WCS.Domain.Inventory;
using WCS.Domain.Routing;
using WCS.Domain.Tasks;
using WCS.Infrastructure.Persistence;

namespace WCS.Infrastructure.Startup;

/// <summary>CR-141. Runs inside a unit of work. History (tasks, transactions, events, audit) and the configuration are never deleted; only the racks (the stock) are removed.</summary>
internal sealed class StartupResetStore(WcsDbContext db) : IStartupResetStore
{
    private static readonly TaskState[] FinalTask = [TaskState.Completed, TaskState.Failed, TaskState.Cancelled];
    private static readonly OrderState[] FinalOrder = [OrderState.Completed, OrderState.Failed, OrderState.Cancelled, OrderState.Redirected];
    private static readonly StationTransactionState[] FinalTx = [StationTransactionState.Completed, StationTransactionState.Failed];

    public async Task<StartupCounts> CountAsync(CancellationToken ct = default) => new(
        await db.TransportOrders.CountAsync(o => !FinalOrder.Contains(o.State), ct),
        await db.StationTransactions.CountAsync(x => !FinalTx.Contains(x.State), ct),
        await db.Tasks.CountAsync(x => !FinalTask.Contains(x.State), ct),
        await db.Reservations.CountAsync(r => r.Status == ReservationStatus.Active, ct),
        await db.Racks.CountAsync(ct));

    public async Task<IReadOnlyList<Guid>> OpenOrderIdsAsync(CancellationToken ct = default) =>
        await db.TransportOrders.AsNoTracking().Where(o => !FinalOrder.Contains(o.State)).OrderBy(o => o.CreatedAt).Select(o => o.Id).ToListAsync(ct);

    public async Task<IReadOnlyList<string>> WipeAsync(DateTimeOffset now, CancellationToken ct = default)
    {
        const string why = "Start-up reset";
        var notes = new List<string>();

        // orders and legs still open after the cancel through the RCS (for example one that needed a person to check): closed in WCS
        foreach (var o in await db.TransportOrders.Include(o => o.Legs).Where(o => !FinalOrder.Contains(o.State)).ToListAsync(ct))
        {
            foreach (var l in o.Legs.Where(l => !l.IsTerminal)) Try(() => l.TransitionTo(LegState.Cancelled, why, WaitKind.None, now), $"leg of order {Short(o.Id)}", notes);
            Try(() => o.TransitionTo(OrderState.Cancelled, why, WaitKind.None, now), $"order {Short(o.Id)}", notes);
        }
        foreach (var x in await db.StationTransactions.Where(x => !FinalTx.Contains(x.State)).ToListAsync(ct)) x.Fail(why, now);
        foreach (var t in await db.Tasks.Include(t => t.History).Where(t => !FinalTask.Contains(t.State)).ToListAsync(ct))
            Try(() => t.TransitionTo(TaskState.Cancelled, why, "StartupReset", now), $"task {Short(t.Id)}", notes);
        foreach (var r in await db.Reservations.Where(r => r.Status == ReservationStatus.Active).ToListAsync(ct)) r.Release(now);

        // the stock: every rack goes; the locations are empty and no longer flagged for reconciliation
        db.Racks.RemoveRange(await db.Racks.ToListAsync(ct));
        foreach (var l in await db.Locations.Where(l => l.ReconciliationRequired).ToListAsync(ct)) l.SetReconciliationRequired(false, now);
        return notes;
    }

    private static string Short(Guid id) => id.ToString()[..8];
    private static void Try(Action a, string what, List<string> notes)
    {
        try { a(); } catch (DomainException ex) { notes.Add($"{what}: {ex.Code}"); }
    }
}
