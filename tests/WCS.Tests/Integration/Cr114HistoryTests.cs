using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using WCS.Application.History;
using WCS.Application.Routing;
using WCS.Domain.Routing;
using WCS.Application.Services;
using WCS.Domain.Common;
using WCS.Domain.Inventory;
using WCS.Domain.Tasks;
using WCS.Domain.Users;
using WCS.Infrastructure.Persistence;
using WCS.Tests.Support;

namespace WCS.Tests.Integration;

/// <summary>CR-114: finished tasks / orders go to the history (nothing deleted), leave the lists, come back on restore; the automatic clean-up is off until an Admin sets days.</summary>
[Collection("Database")]
public class Cr114HistoryTests(DatabaseFixture fixture)
{
    private static async Task<Harness> ReadyAsync(DatabaseFixture f)
    {
        var h = await Harness.CreateAsync(f);
        await h.SeedStandardAsync(bufferCapacity: 4, stationCapacity: 3);
        await h.StockAsync("A1", RackKind.Full, 1);
        return h;
    }

    private static Task<T> History<T>(Harness h, Func<HistoryArchiveService, Task<T>> f) => h.Scoped(sp => f(sp.GetRequiredService<HistoryArchiveService>()));
    private static Task<bool> ListedAsync(Harness h, Guid id, bool archived) =>
        h.Scoped(async sp => (await sp.GetRequiredService<WcsQueries>().ListTasksAsync(null, null, 0, 200, default, archived)).Items.Any(t => t.Id == id));

    [Fact]
    public async Task An_unfinished_task_is_refused_and_stays_in_the_list()
    {
        await using var h = await ReadyAsync(fixture);
        var t = (await h.CreateTaskAsync("BP01", "A1")).Task;
        var ex = await Assert.ThrowsAsync<DomainException>(() => History(h, s => s.ArchiveTaskAsync(t.Id, "admin1", null)));
        Assert.Equal("TASK_NOT_ARCHIVABLE", ex.Code);
        Assert.True(await ListedAsync(h, t.Id, archived: false));
        Assert.Null((await h.GetTaskAsync(t.Id)).ArchivedAt);
    }

    [Fact]
    public async Task A_finished_task_moves_to_the_history_once_keeps_its_records_and_comes_back_on_restore()
    {
        await using var h = await ReadyAsync(fixture);
        var t = (await h.CreateTaskAsync("BP01", "A1")).Task;
        await h.AdvanceUntilAsync(t.Id, TaskState.Completed);
        var historyBefore = (await h.GetTaskAsync(t.Id)).History.Count;

        var first = await History(h, s => s.ArchiveTaskAsync(t.Id, "admin1", "  dọn màn hình  "));
        Assert.True(first.Changed);
        var again = await History(h, s => s.ArchiveTaskAsync(t.Id, "admin1", "again"));
        Assert.False(again.Changed);                                                  // idempotent

        var stored = await h.GetTaskAsync(t.Id);
        Assert.Equal("admin1", stored.ArchivedBy);
        Assert.Equal("dọn màn hình", stored.ArchiveReason);                           // the first reason stays
        Assert.Equal(TaskState.Completed, stored.State);                              // nothing else changed
        Assert.Equal(historyBefore, stored.History.Count);
        Assert.False(await ListedAsync(h, t.Id, archived: false));
        Assert.True(await ListedAsync(h, t.Id, archived: true));

        Assert.True((await History(h, s => s.RestoreTaskAsync(t.Id))).Changed);
        Assert.False((await History(h, s => s.RestoreTaskAsync(t.Id))).Changed);
        Assert.True(await ListedAsync(h, t.Id, archived: false));
        Assert.Null((await h.GetTaskAsync(t.Id)).ArchivedBy);
    }

    [Fact]
    public async Task The_automatic_clean_up_is_off_by_default_and_then_moves_only_items_finished_long_enough_ago()
    {
        await using var h = await ReadyAsync(fixture);
        var done = (await h.CreateTaskAsync("BP01", "A1")).Task;
        await h.AdvanceUntilAsync(done.Id, TaskState.Completed);

        Assert.Equal(0, (await History(h, s => s.GetSettingsAsync())).AutoArchiveDays);
        h.Clock.Advance(TimeSpan.FromDays(30));
        Assert.Equal(0, await History(h, s => s.AutoArchiveAsync()));               // off: nothing moves
        Assert.True(await ListedAsync(h, done.Id, archived: false));

        await Assert.ThrowsAsync<WCS.Application.Common.AppException>(() => History(h, s => s.SaveSettingsAsync(-1, "admin1")));
        Assert.Equal(40, (await History(h, s => s.SaveSettingsAsync(40, "admin1"))).AutoArchiveDays);
        Assert.Equal(0, await History(h, s => s.AutoArchiveAsync()));               // finished 30 days ago < 40
        await h.StockAsync("A2", RackKind.Full, 1);
        var open = (await h.CreateTaskAsync("BP01", "A2")).Task;                       // not finished: never moved
        await History(h, s => s.SaveSettingsAsync(7, "admin1"));
        Assert.Equal(1, await History(h, s => s.AutoArchiveAsync()));
        var moved = await h.GetTaskAsync(done.Id);
        Assert.Equal("system", moved.ArchivedBy);
        Assert.Equal("AUTO_7D", moved.ArchiveReason);
        Assert.Null((await h.GetTaskAsync(open.Id)).ArchivedAt);
        Assert.Equal(0, await History(h, s => s.AutoArchiveAsync()));               // a second pass changes nothing
    }

    [Fact]
    public async Task A_transport_order_in_progress_is_refused_and_a_completed_one_leaves_the_order_list()
    {
        await using var kit = await RoutingKit.CreateAsync(fixture);
        var (_, ver) = await kit.CreateProcessAsync("T-HIST", RequestType.PickupRequest, RackKind.Full, ["A1", "A2"], RoutingKit.MultiLeg("B1", "F1"));
        await kit.PublishAsync(ver);
        await kit.H.StockAsync("A1", RackKind.Full, 1);
        var start = await kit.StartAsync("hist-1", "A1", RequestType.PickupRequest, RackKind.Full);
        var orderId = start.Order.Id; var leg = start.Order.Legs.Single().Id;
        Task<HistoryChangeDto> Archive() => kit.With(sp => sp.GetRequiredService<HistoryArchiveService>().ArchiveOrderAsync(orderId, "admin1", null));
        Task<bool> Listed(bool archived) => kit.With(async sp => (await sp.GetRequiredService<WCS.Application.Abstractions.IUnitOfWork>().ExecuteAsync(
            t => sp.GetRequiredService<IRoutingRepository>().QueryOrdersAsync(null, 0, 200, t, archived))).Items.Any(o => o.Id == orderId));

        Assert.Equal("ORDER_NOT_ARCHIVABLE", (await Assert.ThrowsAsync<DomainException>(Archive)).Code);
        await kit.PickAsync(leg); await kit.DropAsync(leg);
        Assert.Equal(OrderState.Completed, (await kit.OrderAsync(orderId)).State);
        Assert.True((await Archive()).Changed);
        Assert.False(await Listed(archived: false));
        Assert.True(await Listed(archived: true));
        Assert.Equal(OrderState.Completed, (await kit.OrderAsync(orderId)).State);    // nothing else changed
        Assert.True((await kit.With(sp => sp.GetRequiredService<HistoryArchiveService>().RestoreOrderAsync(orderId))).Changed);
        Assert.True(await Listed(archived: false));
    }

    [Fact]
    public async Task Moving_to_the_history_and_the_settings_are_for_the_Admin_only_and_the_lists_take_the_archived_filter()
    {
        await using var h = await ReadyAsync(fixture);
        var t = (await h.CreateTaskAsync("BP01", "A1")).Task;
        await h.AdvanceUntilAsync(t.Id, TaskState.Completed);
        await using var f = new DbApiFactory(fixture);
        using (var scope = f.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<WcsDbContext>();
            db.Users.Add(TestUsers.Make("admin1", UserRole.Admin)); db.Users.Add(TestUsers.Make("op1", UserRole.Operator));
            await db.SaveChangesAsync();
        }
        async Task<HttpClient> As(string user) { var c = f.CreateClient().WithClientHeader(); Assert.Equal(200, await c.LoginAsync(user)); return c; }
        var admin = await As("admin1"); var op = await As("op1");

        Assert.Equal(403, (await op.SendJsonAsync(HttpMethod.Post, $"/api/tasks/{t.Id}/archive", new { reason = "x" })).Status);
        Assert.Equal(403, (await op.SendJsonAsync(HttpMethod.Post, $"/api/tasks/{t.Id}/restore")).Status);
        Assert.Equal(403, (await op.SendJsonAsync(HttpMethod.Post, $"/api/routing/orders/{Guid.NewGuid()}/archive", new { })).Status);
        Assert.Equal(403, (await op.SendJsonAsync(HttpMethod.Put, "/api/history/settings", new { autoArchiveDays = 3 })).Status);

        var archived = await admin.SendJsonAsync(HttpMethod.Post, $"/api/tasks/{t.Id}/archive", new { reason = "old" });
        Assert.Equal(200, archived.Status);
        Assert.True(archived.Root.GetProperty("data").GetProperty("changed").GetBoolean());
        var listed = await op.SendJsonAsync(HttpMethod.Get, "/api/tasks?take=200");
        Assert.DoesNotContain(listed.Root.GetProperty("data").GetProperty("items").EnumerateArray(), x => x.GetProperty("id").GetGuid() == t.Id);
        var history = await op.SendJsonAsync(HttpMethod.Get, "/api/tasks?take=200&archived=true");
        Assert.Contains(history.Root.GetProperty("data").GetProperty("items").EnumerateArray(), x => x.GetProperty("id").GetGuid() == t.Id);
        Assert.Equal(200, (await op.SendJsonAsync(HttpMethod.Get, $"/api/tasks/{t.Id}")).Status);   // the detail stays readable
        Assert.Equal(404, (await admin.SendJsonAsync(HttpMethod.Post, $"/api/routing/orders/{Guid.NewGuid()}/archive", new { })).Status);
        Assert.Equal(400, (await admin.SendJsonAsync(HttpMethod.Put, "/api/history/settings", new { autoArchiveDays = 99999 })).Status);
        Assert.Equal(200, (await admin.SendJsonAsync(HttpMethod.Post, $"/api/tasks/{t.Id}/restore")).Status);
        Assert.Equal(200, (await admin.SendJsonAsync(HttpMethod.Get, "/api/routing/orders?archived=true")).Status);
    }
}
