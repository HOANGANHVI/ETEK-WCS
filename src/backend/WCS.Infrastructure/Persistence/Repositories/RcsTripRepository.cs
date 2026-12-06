using Microsoft.EntityFrameworkCore;
using WCS.Application.RcsTrips;
using WCS.Domain.Rcs;
using WCS.Domain.RcsDiagnostics;
using WCS.Domain.Routing;
using WCS.Domain.Tasks;

namespace WCS.Infrastructure.Persistence.Repositories;

internal sealed class RcsTripRepository(WcsDbContext db) : IRcsTripRepository
{
    public async Task<IReadOnlyList<RcsTripTemplate>> ListTemplatesAsync(CancellationToken ct = default) => await db.RcsTripTemplates.AsNoTracking().OrderBy(x => x.Name).ToListAsync(ct);
    public Task<RcsTripTemplate?> GetTemplateAsync(Guid id, CancellationToken ct = default) => db.RcsTripTemplates.FirstOrDefaultAsync(x => x.Id == id, ct);
    public Task<RcsTripTemplate?> GetTemplateByNameAsync(string name, CancellationToken ct = default) => db.RcsTripTemplates.FirstOrDefaultAsync(x => x.Name == name, ct);
    public void Add(RcsTripTemplate template) => db.RcsTripTemplates.Add(template);
    public void Remove(RcsTripTemplate template) => db.RcsTripTemplates.Remove(template);

    public async Task<IReadOnlyList<RcsTrip>> ListTripsAsync(int take, CancellationToken ct = default) => await db.RcsTrips.AsNoTracking().OrderByDescending(x => x.CreatedAt).Take(take).ToListAsync(ct);
    public Task<RcsTrip?> GetTripAsync(Guid id, CancellationToken ct = default) => db.RcsTrips.FirstOrDefaultAsync(x => x.Id == id, ct);
    public Task<RcsTrip?> GetOpenTripAsync(CancellationToken ct = default) => db.RcsTrips.FirstOrDefaultAsync(x => x.State != RcsTripState.Closed, ct);
    public async Task<IReadOnlyList<RcsTripStep>> ListStepsAsync(Guid tripId, CancellationToken ct = default) => await db.RcsTripSteps.Where(x => x.TripId == tripId).OrderBy(x => x.Order).ToListAsync(ct);
    public void Add(RcsTrip trip) => db.RcsTrips.Add(trip);
    public void Add(RcsTripStep step) => db.RcsTripSteps.Add(step);

    public async Task<int> CountRealWorkAsync(CancellationToken ct = default) =>
        await db.Tasks.CountAsync(t => t.ExecutionMode == ExecutionMode.Real && t.State != TaskState.Completed && t.State != TaskState.Failed && t.State != TaskState.Cancelled, ct)
        + await db.TransportOrders.CountAsync(o => o.ExecutionMode == ExecutionMode.Real && o.State != OrderState.Completed && o.State != OrderState.Failed && o.State != OrderState.Cancelled && o.State != OrderState.Redirected, ct);

    public Task<bool> OwnsTaskCodeAsync(string taskCode, CancellationToken ct = default) => db.RcsTrips.AnyAsync(x => x.RcsTaskId == taskCode, ct);

    public async Task<IReadOnlyList<RcsCallbackLogEntry>> CallbacksAsync(string taskCode, CancellationToken ct = default) =>
        await db.RcsCallbackLog.AsNoTracking().Where(x => x.TaskCode == taskCode).OrderBy(x => x.ReceivedAt).Take(500).ToListAsync(ct);

    public async Task<IReadOnlyList<RcsApiTest>> ExchangesAsync(string reqCodePrefix, CancellationToken ct = default) =>
        await db.RcsApiTests.AsNoTracking().Where(x => x.RequestId.StartsWith(reqCodePrefix)).OrderBy(x => x.ExecutedAt).Take(500).ToListAsync(ct);
}
