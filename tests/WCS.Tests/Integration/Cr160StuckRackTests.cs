using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using WCS.Application.Common;
using WCS.Application.Services;
using WCS.Domain.Common;
using WCS.Domain.Inventory;
using WCS.Domain.Locations;
using WCS.Tests.Support;

namespace WCS.Tests.Integration;

/// <summary>CR-160 – an Admin removes a stuck rack record (unknown state, a task id that no longer runs) that the normal removal refuses. Test data only.</summary>
[Collection("Database")]
public class Cr160StuckRackTests(DatabaseFixture fixture)
{
    [Fact]
    public async Task A_rack_in_an_unknown_state_or_with_a_dead_task_id_is_refused_by_the_normal_removal_and_taken_by_the_forced_one()
    {
        await using var h = await Harness.CreateAsync(fixture);
        var now = h.Clock.UtcNow;
        Guid unknown = default, stale = default;
        await h.Db(async db =>
        {
            var loc = new Location("T160", "T160", LocationType.Buffer, 5, AllowedRackKind.Any, false, now);
            db.Locations.Add(loc);
            var a = new Rack(RackStatus.Unknown, loc.Id, null, null, now); unknown = a.Id;
            var b = new Rack(RackStatus.Full, loc.Id, null, null, now); stale = b.Id;
            db.Racks.AddRange(a, b);
            await db.SaveChangesAsync(); return 0;
        });
        await h.Db(async db => { var r = await db.Racks.SingleAsync(x => x.Id == stale); db.Entry(r).Property(x => x.CurrentTaskId).CurrentValue = Guid.NewGuid(); await db.SaveChangesAsync(); return 0; });   // a task id left behind that no task owns

        Task<Guid> Normal(Guid id) => h.Scoped(sp => sp.GetRequiredService<RackAdminService>().DeleteAsync(id, "count", "admin"));
        Task<Guid> Force(Guid id, string reason = "stuck") => h.Scoped(sp => sp.GetRequiredService<RackAdminService>().ForceRemoveAsync(id, reason, "admin"));
        Assert.Equal("RACK_STATE_UNKNOWN", (await Assert.ThrowsAsync<AppException>(() => Normal(unknown))).Code);
        Assert.Equal("RACK_IN_TRANSPORT", (await Assert.ThrowsAsync<AppException>(() => Normal(stale))).Code);
        Assert.Equal("REASON_REQUIRED", (await Assert.ThrowsAsync<AppException>(() => Force(unknown, " "))).Code);

        await Force(unknown); await Force(stale);
        Assert.Empty(await h.Db(db => db.Racks.Where(r => r.Id == unknown || r.Id == stale).ToListAsync()));
        Assert.Equal(2, await h.Db(db => db.InventoryTransactions.CountAsync(t => t.Note!.Contains("FORCE-removed"))));
    }
}
