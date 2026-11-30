using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using WCS.Api.Api;
using WCS.Application.Auth;
using WCS.Application.Common;
using WCS.Application.Config;
using WCS.Application.RcsTrips;
using WCS.Application.RealDispatch;
using WCS.Domain.Rcs;
using WCS.Domain.Users;
using WCS.Tests.Support;

namespace WCS.Tests.Integration;

/// <summary>
/// CR-082 – a hand-driven RCS test trip against a MOCK of the RCS API. It proves what WCS sends and when; it proves NOTHING about a real RCS, AMR or station.
/// Position codes, task type and taskSeq values are TEST values.
/// </summary>
[Collection("Database")]
public class Cr082RcsTripTests(DatabaseFixture fixture)
{
    private static readonly ActorInfo Admin = new(Guid.NewGuid(), "root", UserRole.Admin);

    private static TripTemplateInput Template() => new("P1 to P2", "TESTTRIP", null,
        [new("P1", "00"), new("P2", "00")],
        [new("Enter and lift", "2", "P1_1", ["rack at P1", "station ready"]), new("Enter and drop", "4", "P2_1", ["P2 empty"])]);

    private sealed record Kit(Harness H, MockRcsServer Rcs) : IAsyncDisposable
    {
        public Task<T> Do<T>(Func<RcsTripService, Task<T>> f) => H.Scoped(sp => f(sp.GetRequiredService<RcsTripService>()));
        public async ValueTask DisposeAsync() { await H.DisposeAsync(); await Rcs.DisposeAsync(); }
    }

    private async Task<Kit> KitAsync(string? taskIdPrefix = "RCS-")
    {
        var rcs = await MockRcsServer.StartAsync();   // the diagnostics path sends no tokenCode (project decision)
        var h = await Harness.CreateAsync(fixture, null, new Dictionary<string, string?> { ["Rcs:Diagnostics:DefaultTimeoutSeconds"] = "1" });
        rcs.GeneratedTaskIdPrefix = taskIdPrefix;
        await h.Scoped<int>(async sp => { await sp.GetRequiredService<ConnectionConfigService>().UpdateRcsAsync(
            new UpdateRcsCommand(true, new RcsSettings("MockRCS", "127.0.0.1", rcs.Port, "http://127.0.0.1", ConnectionOptions.AuthNone, null, 1500), null, false, null, false, "test")); return 0; });
        return new Kit(h, rcs);
    }

    private static async Task<TripView> StartAsync(Kit k)
    {
        var template = await k.Do(s => s.SaveTemplateAsync(Admin, Template()));
        return await k.Do(s => s.StartAsync(Admin, template.Id, true, "site test"));
    }

    private static async Task<string> CodeOf(Func<Task> action) => (await Assert.ThrowsAsync<AppException>(action)).Code;
    private static JsonElement Body(Kit k, string api, int i = 0) => k.Rcs.Bodies(api)[i].RootElement;

    [Fact]
    public async Task A_trip_creates_one_task_and_sends_each_continueTask_only_when_approved_in_order()
    {
        await using var k = await KitAsync();
        var trip = await StartAsync(k);
        Assert.Equal("Running", trip.State);
        Assert.StartsWith("RCS-", trip.RcsTaskId);
        var create = Body(k, "genAgvSchedulingTask");
        Assert.Equal("TESTTRIP", create.GetProperty("taskTyp").GetString());
        Assert.Equal(["P1", "P2"], create.GetProperty("positionCodePath").EnumerateArray().Select(p => p.GetProperty("positionCode").GetString()!));
        Assert.False(create.TryGetProperty("agvCode", out _));
        await k.H.TickAsync(); await k.H.TickAsync();
        Assert.Equal(0, k.Rcs.Count("continueTask"));                                              // nothing by itself

        var first = trip.Steps[0]; var second = trip.Steps[1];
        Assert.Equal(first.Id, trip.NextStepId);
        Assert.Equal("TRIP_STEP_NOT_NEXT", await CodeOf(() => k.Do(s => s.ApproveAsync(Admin, trip.Id, second.Id, [0], true))));
        Assert.Equal("TRIP_CHECKS_INCOMPLETE", await CodeOf(() => k.Do(s => s.ApproveAsync(Admin, trip.Id, first.Id, [0], true))));
        Assert.Equal("TRIP_NO_CALLBACK", await CodeOf(() => k.Do(s => s.ApproveAsync(Admin, trip.Id, first.Id, [0, 1], false))));
        Assert.Equal(0, k.Rcs.Count("continueTask"));

        trip = await k.Do(s => s.ApproveAsync(Admin, trip.Id, first.Id, [0, 1], true));
        var sent = Body(k, "continueTask");
        Assert.Equal((trip.RcsTaskId, "2", first.ReqCode), (sent.GetProperty("taskCode").GetString(), sent.GetProperty("taskSeq").GetString(), sent.GetProperty("reqCode").GetString()));
        Assert.False(sent.TryGetProperty("nextPositionCode", out _));
        Assert.True(first.ReqCode.Length <= 32);
        Assert.Equal(("Accepted", false), (trip.Steps[0].State, trip.Steps[0].CallbackSeenAtApproval));
        Assert.Equal("TRIP_STEP_NOT_NEXT", await CodeOf(() => k.Do(s => s.ApproveAsync(Admin, trip.Id, first.Id, [0, 1], true))));   // a second click sends nothing
        Assert.Equal(1, k.Rcs.Count("continueTask"));
        Assert.Equal("TRIP_STEPS_OPEN", await CodeOf(() => k.Do(s => s.CloseAsync(Admin, trip.Id, true, "x"))));

        // the callback from the wait position of the next step is shown and changes nothing else
        var callback = await k.H.Scoped(sp => sp.GetRequiredService<RcsCallbackService>().HandleAsync(
            $$"""{"reqCode":"cb1","method":"applyFromAgv","robotCode":"1","taskCode":"{{trip.RcsTaskId}}","currentPositionCode":"P2_1"}"""));
        Assert.Equal(("0", RcsCallbackStatus.Ignored), (callback.Code, callback.Status));
        trip = await k.Do(s => s.GetAsync(Admin, trip.Id));
        Assert.True(trip.Steps[1].CallbackAtPosition);
        Assert.Single(trip.Callbacks);
        Assert.Equal(1, k.Rcs.Count("continueTask"));                                              // a callback never sends

        trip = await k.Do(s => s.ApproveAsync(Admin, trip.Id, second.Id, [0], false));
        Assert.Equal("4", Body(k, "continueTask", 1).GetProperty("taskSeq").GetString());
        Assert.True(trip.Steps[1].CallbackSeenAtApproval);
        trip = await k.Do(s => s.CloseAsync(Admin, trip.Id, true, "rack at P2"));
        Assert.Equal(("Closed", "Passed"), (trip.State, trip.Result));
        Assert.Equal(3, trip.Exchanges.Count);
        Assert.Equal(0, await k.H.Db(db => db.Tasks.CountAsync() ));                                // no transport task, no inventory
        Assert.Equal(0, await k.H.Db(db => db.InventoryTransactions.CountAsync()));
        Assert.True(await k.H.Db(db => db.AuditLog.CountAsync(a => a.Action == "RCS_TRIP_CONTINUE")) == 2);
    }

    [Fact]
    public async Task A_refused_or_unknown_continueTask_is_held_and_only_an_Admin_sends_the_same_reqCode_again()
    {
        await using var k = await KitAsync();
        var trip = await StartAsync(k);
        var step = trip.Steps[0];
        k.Rcs.NextContinueCode = "1";
        trip = await k.Do(s => s.ApproveAsync(Admin, trip.Id, step.Id, [0, 1], true));
        Assert.Equal("Rejected", trip.Steps[0].State);
        Assert.Null(trip.NextStepId);
        Assert.Equal("TRIP_STEP_NOT_NEXT", await CodeOf(() => k.Do(s => s.ApproveAsync(Admin, trip.Id, trip.Steps[1].Id, [0], true))));
        await k.H.TickAsync();
        Assert.Equal(1, k.Rcs.Count("continueTask"));

        k.Rcs.NextContinueCode = null;
        k.Rcs.DelayNextContinue = TimeSpan.FromSeconds(4);
        trip = await k.Do(s => s.ResendStepAsync(Admin, trip.Id, step.Id, "checked on the RCS"));
        Assert.Equal("Unknown", trip.Steps[0].State);
        Assert.Equal(Body(k, "continueTask").GetProperty("reqCode").GetString(), Body(k, "continueTask", 1).GetProperty("reqCode").GetString());

        trip = await k.Do(s => s.ConfirmStepAsync(Admin, trip.Id, step.Id, "the AMR lifted the rack"));
        Assert.Equal("Confirmed", trip.Steps[0].State);
        Assert.Equal(trip.Steps[1].Id, trip.NextStepId);
        Assert.Equal(2, k.Rcs.Count("continueTask"));
    }

    [Fact]
    public async Task Two_approvals_at_the_same_time_send_one_request()
    {
        await using var k = await KitAsync();
        var trip = await StartAsync(k);
        var step = trip.Steps[0];
        k.Rcs.DelayNextContinue = TimeSpan.FromMilliseconds(500);
        var results = await Task.WhenAll(Enumerable.Range(0, 4).Select(async _ =>
        {
            try { await k.Do(s => s.ApproveAsync(Admin, trip.Id, step.Id, [0, 1], true)); return true; }
            catch (AppException) { return false; }
        }));
        Assert.Equal(1, results.Count(x => x));
        Assert.Equal(1, k.Rcs.Count("continueTask"));
    }

    [Fact]
    public async Task Only_one_trip_is_open_a_confirmation_is_required_and_Real_work_blocks_a_new_trip()
    {
        await using var k = await KitAsync();
        var template = await k.Do(s => s.SaveTemplateAsync(Admin, Template()));
        Assert.Equal("TRIP_REAL_NOT_CONFIRMED", await CodeOf(() => k.Do(s => s.StartAsync(Admin, template.Id, false, "x"))));
        Assert.Equal("REASON_REQUIRED", await CodeOf(() => k.Do(s => s.StartAsync(Admin, template.Id, true, " "))));
        Assert.Equal(0, k.Rcs.Count("genAgvSchedulingTask"));
        var trip = await k.Do(s => s.StartAsync(Admin, template.Id, true, "first"));
        Assert.Equal("TRIP_ALREADY_OPEN", await CodeOf(() => k.Do(s => s.StartAsync(Admin, template.Id, true, "second"))));
        await k.Do(s => s.CancelTaskAsync(Admin, trip.Id, "stop"));
        var cancel = Body(k, "cancelTask");
        Assert.Equal(("0", trip.RcsTaskId), (cancel.GetProperty("forceCancel").GetString(), cancel.GetProperty("taskCode").GetString()));
        await k.Do(s => s.CloseAsync(Admin, trip.Id, false, "cancelled"));
        Assert.Equal("TRIP_NOT_RUNNING", await CodeOf(() => k.Do(s => s.ApproveAsync(Admin, trip.Id, trip.Steps[0].Id, [0, 1], true))));
        Assert.Equal(1, k.Rcs.Count("genAgvSchedulingTask"));

        // an unfinished Real task blocks a new trip
        await k.H.SeedStandardAsync(bufferCapacity: 5);
        await k.H.StockAsync("F1", WCS.Domain.Common.RackKind.Full, 1);
        var work = (await k.H.CreateTaskAsync("BP05", "F5", "cr082-real")).Task;
        Assert.True(work.State is not ("Completed" or "Failed" or "Cancelled"));
        await fixture.ExecAsync($"UPDATE transport_tasks SET \"ExecutionMode\" = 'Real' WHERE \"Id\" = '{work.Id}'");   // an unfinished task of the Real mode
        Assert.Equal("TRIP_REAL_WORK_ACTIVE", await CodeOf(() => k.Do(s => s.StartAsync(Admin, template.Id, true, "third"))));
    }

    [Fact]
    public async Task A_create_without_a_known_result_waits_for_the_Admin()
    {
        await using var k = await KitAsync(taskIdPrefix: null);
        await k.H.Scoped<int>(async sp => { await sp.GetRequiredService<ConnectionConfigService>().UpdateRcsAsync(   // nothing listens: the result of the create request is unknown
            new UpdateRcsCommand(true, new RcsSettings("Closed", "127.0.0.1", 1, "http://127.0.0.1", ConnectionOptions.AuthNone, null, 1000), null, false, null, false, "test")); return 0; });
        var trip = await StartAsync(k);
        Assert.Equal("CreateUnknown", trip.State);
        Assert.Null(trip.NextStepId);
        trip = await k.Do(s => s.AdoptTaskIdAsync(Admin, trip.Id, "SEEN-ON-RCS", "read on the RCS task list"));
        Assert.Equal(("Running", "SEEN-ON-RCS"), (trip.State, trip.RcsTaskId));
    }

    [Fact]
    public async Task Invalid_templates_are_refused_and_everything_is_for_Admins_only()
    {
        await using var k = await KitAsync();
        var good = Template();
        foreach (var bad in new[]
        {
            good with { TaskTyp = "" }, good with { Path = [new("P1", "00")] }, good with { Path = [new("P1", "99"), new("P2", "00")] },
            good with { Steps = [] }, good with { Steps = [good.Steps[0], good.Steps[0]] }, good with { Steps = [good.Steps[0] with { Checks = [] }] }, good with { AgvCode = "123456" },
        })
            Assert.Equal("TRIP_INVALID", await CodeOf(() => k.Do(s => s.SaveTemplateAsync(Admin, bad))));
        var operatorActor = new ActorInfo(Guid.NewGuid(), "op", UserRole.Operator);
        Assert.Equal("RCS_DIAG_ADMIN_ONLY", await CodeOf(() => k.Do(s => s.SaveTemplateAsync(operatorActor, good))));
        Assert.Equal(0, k.Rcs.Count("genAgvSchedulingTask"));
    }

    [Theory]
    [InlineData("127.0.0.1", "/api/auth/login", true)]
    [InlineData("::1", "/api/rcs-trips", true)]
    [InlineData("192.0.2.10", "/api/auth/login", false)]
    [InlineData("192.0.2.10", "/", false)]
    [InlineData("192.0.2.10", "/rcs/agv/agvCallbackService/agvCallback", true)]
    public void A_backend_limited_to_the_callback_answers_other_machines_only_there(string remote, string path, bool allowed) =>
        Assert.Equal(allowed, RemoteAccess.Allowed(IPAddress.Parse(remote), new PathString(path), "/rcs/agv/agvCallbackService/agvCallback"));

    [Fact]
    public async Task The_log_file_holds_the_requests_the_refused_callbacks_and_no_secret()
    {
        await fixture.ResetAsync();
        await using var rcs = await MockRcsServer.StartAsync();
        await using var f = new DbApiFactory(fixture).WithWebHostBuilder(b => b.ConfigureAppConfiguration((_, c) => c.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Logging:SystemLog:Enabled"] = "true", ["Rcs:RealDispatch:Callback:Enabled"] = "true", ["Rcs:RealDispatch:Callback:SharedSecret"] = "export-secret-82",
        })));
        using (var scope = f.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<WCS.Infrastructure.Persistence.WcsDbContext>();
            db.Users.Add(TestUsers.Make("root", UserRole.Admin));
            await db.SaveChangesAsync();
        }
        var admin = f.CreateClient().WithClientHeader();
        (await admin.PostAsJsonAsync("/api/auth/login", new { username = "root", password = TestUsers.Password })).EnsureSuccessStatusCode();
        (await admin.PutAsJsonAsync("/api/config/rcs", new { enabled = true, systemName = "Mock", host = "127.0.0.1", port = rcs.Port, baseUrl = "http://127.0.0.1", authMode = "None", timeoutMs = 2000, clearPassword = false, clearToken = false, updatedBy = "t" })).EnsureSuccessStatusCode();
        var template = (await (await admin.PutAsJsonAsync("/api/rcs-trips/templates", Template())).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("id").GetGuid();
        (await admin.PostAsJsonAsync("/api/rcs-trips", new { templateId = template, confirmRealRcs = true, reason = "export test" })).EnsureSuccessStatusCode();
        // a callback without the secret is refused: it must still be visible in the file
        var refused = await f.CreateClient().PostAsJsonAsync("/rcs/agv/agvCallbackService/agvCallback", new { reqCode = "refused-1", method = "applyToAgv", taskCode = "X", robotCode = "1", tokenCode = "rcs-token-value" });
        Assert.Equal(401, (int)refused.StatusCode);

        string text = "";
        for (var i = 0; i < 60 && !(text.Contains("RCS_CALLBACK_HTTP") && text.Contains("refused-1") && text.Contains("RCS_TRIP_ANSWER")); i++)
        {   // the system log is written in the background
            await Task.Delay(500);
            var res = await admin.GetAsync("/api/rcs-trips/log?hours=1");
            Assert.Equal(200, (int)res.StatusCode);
            Assert.Contains("wcs-rcs-trip-log-", res.Content.Headers.ContentDisposition?.FileName);
            text = await res.Content.ReadAsStringAsync();
        }
        using var doc = JsonDocument.Parse(text);
        Assert.Equal("genAgvSchedulingTask", doc.RootElement.GetProperty("requestsToRcs")[0].GetProperty("api").GetString());
        Assert.Single(doc.RootElement.GetProperty("trips").EnumerateArray());
        Assert.Contains("RCS_CALLBACK_HTTP", text); Assert.Contains("refused-1", text); Assert.Contains("401", text); Assert.Contains("RCS_TRIP_ANSWER", text);
        Assert.DoesNotContain("export-secret-82", text); Assert.DoesNotContain("rcs-token-value", text); Assert.DoesNotContain(TestUsers.Password, text);
        Assert.True(doc.RootElement.GetProperty("configuration").GetProperty("callback").GetProperty("secretSet").GetBoolean());
        Assert.Equal(401, (int)(await f.CreateClient().WithClientHeader().GetAsync("/api/rcs-trips/log")).StatusCode);
    }

    [Fact]
    public async Task The_API_is_closed_to_an_Operator()
    {
        await fixture.ResetAsync();
        await using var f = new DbApiFactory(fixture);
        using (var scope = f.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<WCS.Infrastructure.Persistence.WcsDbContext>();
            db.Users.Add(TestUsers.Make("oper", UserRole.Operator));
            await db.SaveChangesAsync();
        }
        var c = f.CreateClient().WithClientHeader();
        Assert.Equal(401, (int)(await c.GetAsync("/api/rcs-trips")).StatusCode);
        (await c.PostAsJsonAsync("/api/auth/login", new { username = "oper", password = TestUsers.Password })).EnsureSuccessStatusCode();
        Assert.Equal(403, (int)(await c.GetAsync("/api/rcs-trips")).StatusCode);
        Assert.Equal(403, (int)(await c.PostAsJsonAsync("/api/rcs-trips", new { templateId = Guid.NewGuid(), confirmRealRcs = true, reason = "x" })).StatusCode);
    }
}
