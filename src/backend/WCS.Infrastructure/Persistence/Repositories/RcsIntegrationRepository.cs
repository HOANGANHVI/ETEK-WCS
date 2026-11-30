using Microsoft.EntityFrameworkCore;
using WCS.Application.RcsIntegration;
using WCS.Domain.Rcs;
using WCS.Domain.RcsDiagnostics;
using WCS.Infrastructure.ModeControl;

namespace WCS.Infrastructure.Persistence.Repositories;

/// <summary>CR-080: sessions, continueTask outbox and callback inbox. Lookups also see rows added in the current unit of work.</summary>
internal sealed class RcsIntegrationRepository(WcsDbContext db) : IRcsIntegrationRepository
{
    public async Task<RcsTaskSession?> GetSessionAsync(Guid id, CancellationToken ct) => await db.RcsTaskSessions.FindAsync([id], ct);

    public async Task<RcsTaskSession?> GetSessionByRequestCodeAsync(string requestCode, CancellationToken ct) =>
        db.RcsTaskSessions.Local.FirstOrDefault(s => s.RequestCode == requestCode) ?? await db.RcsTaskSessions.FirstOrDefaultAsync(s => s.RequestCode == requestCode, ct);

    public async Task<RcsTaskSession?> FindSessionByTaskCodeAsync(string taskCode, CancellationToken ct) =>
        await db.RcsTaskSessions.FirstOrDefaultAsync(s => s.RcsTaskId == taskCode, ct) ?? await db.RcsTaskSessions.FirstOrDefaultAsync(s => s.RequestCode == taskCode, ct);

    public async Task<(RcsSessionOwner Kind, Guid? Id)> FindOwnerAsync(string requestCode, CancellationToken ct)
    {
        if (await db.Tasks.AsNoTracking().Where(t => t.RcsRequestCode == requestCode).Select(t => (Guid?)t.Id).FirstOrDefaultAsync(ct) is { } task) return (RcsSessionOwner.Task, task);
        if (await db.TransportLegs.AsNoTracking().Where(l => l.AgvRequestCode == requestCode).Select(l => (Guid?)l.Id).FirstOrDefaultAsync(ct) is { } leg) return (RcsSessionOwner.Leg, leg);
        return (RcsSessionOwner.Unknown, null);
    }

    public void Add(RcsTaskSession session) => db.RcsTaskSessions.Add(session);

    public async Task<IReadOnlyList<RcsTaskSession>> ListSessionsAsync(IReadOnlyCollection<RcsSessionState> states, DateTimeOffset? statusCheckedBefore, int take, CancellationToken ct)
    {
        var q = db.RcsTaskSessions.Where(s => states.Contains(s.State));
        if (statusCheckedBefore is { } before) q = q.Where(s => (s.StatusCheckedAt ?? s.CreatedAt) <= before);
        return await q.OrderBy(s => s.StatusCheckedAt ?? s.CreatedAt).Take(take).ToListAsync(ct);
    }

    public async Task<RcsContinueRequest?> GetContinueAsync(string requestCode, string triggerKey, CancellationToken ct) =>
        db.RcsContinueRequests.Local.FirstOrDefault(c => c.RequestCode == requestCode && c.TriggerKey == triggerKey)
        ?? await db.RcsContinueRequests.FirstOrDefaultAsync(c => c.RequestCode == requestCode && c.TriggerKey == triggerKey, ct);

    public async Task<RcsContinueRequest?> GetContinueByIdAsync(Guid id, CancellationToken ct) => await db.RcsContinueRequests.FindAsync([id], ct);

    public async Task<IReadOnlyList<RcsContinueRequest>> ListContinuesAsync(IReadOnlyCollection<RcsContinueState> states, int take, CancellationToken ct) =>
        await db.RcsContinueRequests.Where(c => states.Contains(c.State)).OrderBy(c => c.CreatedAt).Take(take).ToListAsync(ct);

    public void Add(RcsContinueRequest request) => db.RcsContinueRequests.Add(request);

    public async Task<RcsCallbackLogEntry?> GetCallbackAsync(Guid id, CancellationToken ct) => await db.RcsCallbackLog.FindAsync([id], ct);

    public Task<RcsCallbackLogEntry?> FindCallbackAsync(string reqCode, string taskCode, string bodyHash, CancellationToken ct) =>
        db.RcsCallbackLog.FirstOrDefaultAsync(c => c.ReqCode == reqCode && c.TaskCode == taskCode && c.BodyHash == bodyHash, ct);

    public Task<bool> AnyCallbackAsync(string reqCode, string taskCode, CancellationToken ct) => db.RcsCallbackLog.AnyAsync(c => c.ReqCode == reqCode && c.TaskCode == taskCode, ct);

    public void Add(RcsCallbackLogEntry callback) => db.RcsCallbackLog.Add(callback);

    public string Mask(string body) => RcsPayloadMasker.MaskText(body);

    public async Task<IReadOnlyList<RcsCallbackLogEntry>> ListCallbacksAsync(IReadOnlyCollection<RcsCallbackState> states, DateTimeOffset since, int take, CancellationToken ct) =>
        await db.RcsCallbackLog.AsNoTracking().Where(c => states.Contains(c.State) && c.ReceivedAt >= since).OrderByDescending(c => c.ReceivedAt).Take(take).ToListAsync(ct);
}
