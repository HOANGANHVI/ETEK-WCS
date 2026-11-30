using Microsoft.EntityFrameworkCore;
using WCS.Application.Routing;
using WCS.Domain.Rcs;
using WCS.Domain.Routing;

namespace WCS.Infrastructure.Persistence.Repositories;

internal sealed class RcsPlanRepository(WcsDbContext db) : IRcsPlanRepository
{
    public async Task<IReadOnlyList<ProcessRcsPlan>> ListAsync(CancellationToken ct = default) => await db.ProcessRcsPlans.OrderBy(x => x.ProcessCode).ToListAsync(ct);
    public async Task<ProcessRcsPlan?> GetAsync(string processCode, CancellationToken ct = default) =>
        db.ProcessRcsPlans.Local.FirstOrDefault(x => x.ProcessCode == processCode) ?? await db.ProcessRcsPlans.FirstOrDefaultAsync(x => x.ProcessCode == processCode, ct);
    public void Add(ProcessRcsPlan plan) => db.ProcessRcsPlans.Add(plan);
    public void Remove(ProcessRcsPlan plan) => db.ProcessRcsPlans.Remove(plan);

    public async Task<(Guid LegId, Guid OrderId, string ProcessCode)?> LegOfRequestCodeAsync(string requestCode, CancellationToken ct = default)
    {
        var row = await (from l in db.TransportLegs.AsNoTracking() join o in db.TransportOrders.AsNoTracking() on l.OrderId equals o.Id
                         where l.AgvRequestCode == requestCode select new { l.Id, OrderId = o.Id, o.ProcessCode }).FirstOrDefaultAsync(ct);
        return row is null ? null : (row.Id, row.OrderId, row.ProcessCode);
    }

    public async Task<LegTriggerState?> GetStateAsync(Guid legId, LegPhase phase, CancellationToken ct = default) =>
        db.LegTriggerStates.Local.FirstOrDefault(x => x.LegId == legId && x.Phase == phase) ?? await db.LegTriggerStates.FirstOrDefaultAsync(x => x.LegId == legId && x.Phase == phase, ct);

    public async Task<IReadOnlyList<LegTriggerState>> ListStatesAsync(Guid legId, CancellationToken ct = default) => await db.LegTriggerStates.Where(x => x.LegId == legId).OrderBy(x => x.Phase).ToListAsync(ct);

    public async Task<IReadOnlyList<LegTriggerState>> OpenStatesAsync(CancellationToken ct = default) =>
        await (from s in db.LegTriggerStates
               join l in db.TransportLegs on s.LegId equals l.Id
               join o in db.TransportOrders on s.OrderId equals o.Id
               where s.Stage != LegTriggerStage.Completed && o.ExecutionMode == ExecutionMode.Real
                     && o.State != OrderState.Completed && o.State != OrderState.Failed && o.State != OrderState.Cancelled
                     && l.State != LegState.Completed && l.State != LegState.Failed && l.State != LegState.Cancelled
               orderby s.UpdatedAt, s.Phase
               select s).ToListAsync(ct);

    public void Add(LegTriggerState state) => db.LegTriggerStates.Add(state);
}
