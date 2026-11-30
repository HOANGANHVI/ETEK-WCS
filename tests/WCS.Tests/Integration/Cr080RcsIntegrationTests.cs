using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using WCS.Application.Abstractions;
using WCS.Application.Config;
using WCS.Application.RcsIntegration;
using WCS.Application.RealDispatch;
using WCS.Application.Services;
using WCS.Domain.Common;
using WCS.Domain.Rcs;
using WCS.Domain.Tasks;
using WCS.Tests.Support;
using Xunit;

namespace WCS.Tests.Integration;

/// <summary>
/// CR-080 (S1, S2) against the MOCK RCS: session and task ids, the callback inbox, the continueTask outbox, held tasks, status reading and session closing.
/// A passing test here proves nothing about a real RCS-2000, a real AMR or a PLC.
/// </summary>
[Collection("Database")]
public sealed class Cr080RcsIntegrationTests(DatabaseFixture fixture)
{
    private const string Token = "tok-123";

    private async Task<(Harness H, MockRcsServer Rcs)> SetupAsync(int timeout = 5, Action<MockRcsServer>? mock = null)
    {
        var rcs = await MockRcsServer.StartAsync(Token);
        mock?.Invoke(rcs);
        var cfg = new Dictionary<string, string?>
        {
            ["Rcs:RealDispatch:Enabled"] = "true", ["Rcs:RealDispatch:TimeoutSeconds"] = timeout.ToString(), ["Rcs:RealDispatch:StatusCheckSeconds"] = "5",
            ["Rcs:RealDispatch:Processes:Bp05:TaskTyp"] = "F01", ["Rcs:RealDispatch:Processes:Bp05:PositionPath:0"] = "Source", ["Rcs:RealDispatch:Processes:Bp05:PositionPath:1"] = "Request",
            ["Rcs:RealDispatch:Callback:Enabled"] = "true", ["Rcs:RealDispatch:Callback:SharedSecret"] = "cb-secret",
            ["Rcs:Dispatch:Mode"] = "RcsManaged",
        };
        foreach (var code in new[] { "A1", "A2", "B1", "B2", "F1", "F2", "F3", "F4", "F5" })
        { cfg[$"Rcs:RealDispatch:Locations:{code}:PositionCode"] = "P-" + code; cfg[$"Rcs:RealDispatch:Locations:{code}:Type"] = "00"; }
        var h = await Harness.CreateAsync(fixture, null, cfg);
        await h.SeedStandardAsync(bufferCapacity: 20, stationCapacity: 1);
        await h.StockAsync("F1", RackKind.Full, 5);
        await h.Scoped(sp => sp.GetRequiredService<ConnectionConfigService>().UpdateRcsAsync(
            new UpdateRcsCommand(true, new RcsSettings("MockRCS", "127.0.0.1", rcs.Port, "http://127.0.0.1", ConnectionOptions.AuthToken, null, 5000), null, false, Token, false, "test")));
        return (h, rcs);
    }

    private static string Cb(string req, string method, string task, string extra = "") =>
        $$"""{"reqCode":"{{req}}","method":"{{method}}","robotCode":"34296","taskCode":"{{task}}","currentPositionCode":"E1_1","callCode":"E1","mapCode":"CC","seq":"","subTaskNum":"","tokenCode":"do-not-keep","reqTime":"2026-11-29 18:08:26"{{extra}}}""";
    private static Task<RcsCallbackResult> Handle(Harness h, string body) => h.Scoped(sp => sp.GetRequiredService<RcsCallbackService>().HandleAsync(body));
    private static Task<RcsTaskSession> SessionOf(Harness h, TransportTask t) => h.Db(db => db.RcsTaskSessions.AsNoTracking().SingleAsync(s => s.RequestCode == t.RcsRequestCode));
    private static Task<List<RcsContinueRequest>> Continues(Harness h) => h.Db(db => db.RcsContinueRequests.AsNoTracking().ToListAsync());
    private static Task Admin(Harness h, Func<RcsIntegrationService, Task> action) => h.Scoped(async sp => { await action(sp.GetRequiredService<RcsIntegrationService>()); return 0; });
    private static async Task Ticks(Harness h, int count, int seconds = 6)
    {
        for (var i = 0; i < count; i++) { h.Clock.Advance(TimeSpan.FromSeconds(seconds)); await h.TickAsync(); }
    }

    /// <summary>A BP-05 task that the (mock) RCS accepted, is executing and whose rack an operator confirms as picked: the point where WCS asks to continue.</summary>
    private static async Task<TransportTask> ExecutingAsync(Harness h, string key)
    {
        var t = (await h.CreateTaskAsync("BP05", "F5", key)).Task;
        var session = await SessionOf(h, await h.GetTaskAsync(t.Id));
        await Handle(h, Cb("start-" + key, "start", session.RcsTaskId!));
        Assert.Equal(TaskState.Executing, (await h.GetTaskAsync(t.Id)).State);
        return await h.GetTaskAsync(t.Id);
    }

    private static Task<SignalResult> Operator(Harness h, Guid task, SignalKind kind) =>
        h.Scoped(sp => sp.GetRequiredService<ITaskOrchestrator>().HandleSignalAsync(new TaskSignal(kind, task, Source: ConfirmationSource.Operator, User: "operator")));

    // ================================================================================================ S1
    [Fact]
    public async Task The_task_id_returned_by_the_RCS_is_kept_apart_from_the_WCS_codes_and_used_for_query_continue_and_callbacks()
    {
        var (h, rcs) = await SetupAsync(mock: m => m.GeneratedTaskIdPrefix = "RCSGEN"); await using var _h = h; await using var _r = rcs;
        var t = await ExecutingAsync(h, "ids");
        var s = await SessionOf(h, t);
        Assert.NotEqual(s.Id, t.Id); Assert.Equal(RcsSessionOwner.Task, s.OwnerKind); Assert.Equal(t.Id, s.OwnerId);
        Assert.Equal("RCSGEN0", s.RcsTaskId); Assert.Equal(RcsTaskIdSource.CreateResponse, s.TaskIdSource); Assert.NotEqual(s.RequestCode, s.RcsTaskId);
        Assert.Equal("RCSGEN0", t.RcsTaskCode);

        await Operator(h, t.Id, SignalKind.PickConfirmed);
        var body = Assert.Single(rcs.Bodies("continueTask")).RootElement;
        Assert.Equal("RCSGEN0", body.GetProperty("taskCode").GetString());
        Assert.False(body.TryGetProperty("agvCode", out _)); Assert.False(body.TryGetProperty("podCode", out _)); Assert.False(body.TryGetProperty("wbCode", out _));
        Assert.Equal(TaskState.Executing, (await h.GetTaskAsync(t.Id)).State);
        var row = Assert.Single(await Continues(h));
        Assert.Equal(RcsContinueState.Accepted, row.State); Assert.Equal("0", row.ResponseCode); Assert.Equal(200, row.HttpStatus); Assert.Equal(1, row.Attempts);

        await Ticks(h, 2);
        Assert.Contains(rcs.Bodies("queryTaskStatus"), q => q.RootElement.GetProperty("taskCodes")[0].GetString() == "RCSGEN0");
    }

    [Fact]
    public async Task Observed_methods_are_stored_masked_and_acknowledged_without_changing_the_task()
    {
        var (h, rcs) = await SetupAsync(); await using var _h = h; await using var _r = rcs;
        var t = await ExecutingAsync(h, "methods");
        foreach (var (method, i) in new[] { "Move", "applyToAgv", "release", "tranfer", "applyFromAgv", "release" }.Select((m, i) => (m, i)))
        {
            var r = await Handle(h, Cb($"m{i}", method, t.RcsTaskCode!));
            Assert.Equal("0", r.Code); Assert.Equal(RcsCallbackStatus.Unclassified, r.Status);
        }
        Assert.Equal(TaskState.Executing, (await h.GetTaskAsync(t.Id)).State);
        Assert.Null((await h.GetTaskAsync(t.Id)).PickConfirmedAt);
        Assert.Equal(RcsSessionState.Active, (await SessionOf(h, t)).State);                         // "release" closes nothing
        Assert.Equal(0, rcs.Count("continueTask"));
        var rows = await h.Db(db => db.RcsCallbackLog.AsNoTracking().Where(c => c.State == WCS.Domain.RcsDiagnostics.RcsCallbackState.Unclassified).ToListAsync());
        Assert.Equal(6, rows.Count);
        Assert.All(rows, c => { Assert.Contains("E1_1", c.RequestJson); Assert.DoesNotContain("do-not-keep", c.RequestJson); Assert.NotNull(c.SessionId); });
    }

    [Fact]
    public async Task A_repeat_is_counted_once_another_content_is_a_conflict_and_an_unmatched_callback_waits()
    {
        var (h, rcs) = await SetupAsync(); await using var _h = h; await using var _r = rcs;
        var t = await ExecutingAsync(h, "dup");
        var first = await Handle(h, Cb("d1", "Move", t.RcsTaskCode!));
        var again = await Handle(h, Cb("d1", "Move", t.RcsTaskCode!).Replace("18:08:26", "18:09:00"));   // re-sent: only reqTime differs
        var other = await Handle(h, Cb("d1", "end", t.RcsTaskCode!));                                    // same reqCode, another content
        Assert.Equal(RcsCallbackStatus.Duplicate, again.Status); Assert.Equal(RcsCallbackStatus.Conflict, other.Status);
        Assert.All(new[] { first, again, other }, r => Assert.Equal("0", r.Code));
        Assert.False((await h.GetTaskAsync(t.Id)).RequiresReconciliation);                               // the conflicting "end" was not applied
        var lost = await Handle(h, Cb("u1", "start", "NOBODY"));
        Assert.Equal(RcsCallbackStatus.Unmatched, lost.Status); Assert.Equal("0", lost.Code);
        await Ticks(h, 2);
        var attention = await h.Scoped(sp => sp.GetRequiredService<RcsIntegrationService>().AttentionAsync());
        Assert.Contains(attention.Callbacks, c => c.TaskCode == "NOBODY" && c.State == "Unmatched");
        Assert.Contains(attention.Callbacks, c => c.State == "Conflict");
        Assert.Equal(1, await h.Db(db => db.RcsCallbackLog.CountAsync(c => c.ReqCode == "d1" && c.DuplicateCount == 1)));
    }

    [Fact]
    public async Task A_callback_that_cannot_be_saved_is_answered_as_failed_and_an_incomplete_one_is_kept()
    {
        var (h, rcs) = await SetupAsync(); await using var _h = h; await using var _r = rcs;
        var bad = await Handle(h, """{"reqCode":"n1","method":"Move","robotCode":"1","taskCode":"x","currentPositionCode":"a\u0000b"}""");   // the database cannot hold it
        Assert.Equal("1", bad.Code); Assert.Equal(RcsCallbackStatus.NotSaved, bad.Status);
        var incomplete = await Handle(h, """{"reqCode":"n2","method":"Move","taskCode":"x"}""");
        Assert.Equal("1", incomplete.Code); Assert.Equal(RcsCallbackStatus.Invalid, incomplete.Status);
        Assert.Equal(1, await h.Db(db => db.RcsCallbackLog.CountAsync()));
    }

    // ================================================================================================ S2
    [Fact]
    public async Task A_rejected_continue_keeps_task_rack_and_reservations_and_is_never_sent_again_by_itself()
    {
        var (h, rcs) = await SetupAsync(); await using var _h = h; await using var _r = rcs;
        var t = await ExecutingAsync(h, "rej");
        rcs.NextContinueCode = "1";
        await Operator(h, t.Id, SignalKind.PickConfirmed);
        var reservations = await h.Db(db => db.Reservations.CountAsync(r => r.ClosedAt == null));
        await Ticks(h, 5, 120);
        var held = await h.GetTaskAsync(t.Id);
        Assert.Equal(TaskState.Continuing, held.State); Assert.True(held.ContinueHeld); Assert.True(held.RequiresReconciliation); Assert.Null(held.FinishedAt);
        Assert.Equal(1, rcs.Count("continueTask")); Assert.Equal(0, rcs.Count("cancelTask"));
        Assert.Equal(reservations, await h.Db(db => db.Reservations.CountAsync(r => r.ClosedAt == null)));
        Assert.Equal(RcsContinueState.Rejected, Assert.Single(await Continues(h)).State);
        Assert.Single(held.History, x => x.EventName == "RECONCILIATION_REQUIRED");
    }

    [Fact]
    public async Task A_timeout_stays_unknown_although_the_task_is_executing_and_an_Admin_resend_keeps_the_reqCode()
    {
        var (h, rcs) = await SetupAsync(timeout: 1); await using var _h = h; await using var _r = rcs;
        var t = await ExecutingAsync(h, "tmo");
        rcs.DelayNextContinue = TimeSpan.FromSeconds(3);
        await Operator(h, t.Id, SignalKind.PickConfirmed);
        Assert.Equal("2", rcs.TaskOf(t.RcsTaskCode!)!.Status);                                       // the TASK is executing: that proves nothing about this request
        await Ticks(h, 5, 120);
        var held = await h.GetTaskAsync(t.Id);
        Assert.Equal(TaskState.Continuing, held.State); Assert.True(held.ContinueHeld);
        var row = Assert.Single(await Continues(h));
        Assert.Equal(RcsContinueState.Unknown, row.State); Assert.Equal(1, rcs.Count("continueTask"));

        await Assert.ThrowsAnyAsync<Exception>(() => Admin(h, s => s.ResendContinueAsync(row.Id, " ", "admin")));   // a reason is required
        await Admin(h, s => s.ResendContinueAsync(row.Id, "checked on the RCS: not continued", "admin"));
        await Ticks(h, 2);
        var sent = rcs.Bodies("continueTask").Select(b => b.RootElement.GetProperty("reqCode").GetString()).ToList();
        Assert.Equal(2, sent.Count); Assert.Single(sent.Distinct());
        var after = await h.GetTaskAsync(t.Id);
        Assert.Equal(TaskState.Executing, after.State); Assert.False(after.ContinueHeld); Assert.False(after.RequiresReconciliation);
    }

    [Fact]
    public async Task An_Admin_confirmation_continues_without_sending_anything()
    {
        var (h, rcs) = await SetupAsync(); await using var _h = h; await using var _r = rcs;
        var t = await ExecutingAsync(h, "conf");
        rcs.NextContinueCode = "99";
        await Operator(h, t.Id, SignalKind.PickConfirmed);
        await Ticks(h, 1);
        await Admin(h, s => s.ConfirmContinueAsync((Continues(h).GetAwaiter().GetResult())[0].Id, "seen moving on site", "admin"));
        await Ticks(h, 1);
        Assert.Equal(TaskState.Executing, (await h.GetTaskAsync(t.Id)).State); Assert.Equal(1, rcs.Count("continueTask"));
    }

    [Fact]
    public async Task A_request_interrupted_by_a_restart_becomes_unknown_and_is_not_sent()
    {
        var (h, rcs) = await SetupAsync(); await using var _h = h; await using var _r = rcs;
        var t = await ExecutingAsync(h, "restart");
        var claim = await h.Scoped(sp => sp.GetRequiredService<RcsIntegrationService>().ClaimContinueAsync(t.RcsRequestCode, "F2", "fixed-req-code"));
        Assert.True(claim.Send);                                                                     // WCS "stops" here, before any answer
        Assert.False((await h.Scoped(sp => sp.GetRequiredService<RcsIntegrationService>().ClaimContinueAsync(t.RcsRequestCode, "F2", "another"))).Send);
        await Ticks(h, 1, 120);
        Assert.Equal(RcsContinueState.Unknown, Assert.Single(await Continues(h)).State); Assert.Equal(0, rcs.Count("continueTask"));
    }

    [Fact]
    public async Task An_interrupted_RCS_task_flags_the_task_and_releases_nothing()
    {
        var (h, rcs) = await SetupAsync(); await using var _h = h; await using var _r = rcs;
        var t = await ExecutingAsync(h, "int");
        rcs.SetStatus(t.RcsTaskCode!, "10");
        await Ticks(h, 3);
        var after = await h.GetTaskAsync(t.Id);
        Assert.Equal(TaskState.Executing, after.State); Assert.True(after.RequiresReconciliation);
        Assert.Equal(RcsSessionState.RcsInterrupted, (await SessionOf(h, t)).State);
        Assert.Single(after.History, x => x.EventName == "RECONCILIATION_REQUIRED");
    }

    [Fact]
    public async Task RCS_completed_alone_closes_nothing_and_a_confirmed_drop_then_closes_a_session_without_a_PLC_station()
    {
        var (h, rcs) = await SetupAsync(); await using var _h = h; await using var _r = rcs;
        var t = await ExecutingAsync(h, "done");
        await Operator(h, t.Id, SignalKind.PickConfirmed);
        rcs.SetStatus(t.RcsTaskCode!, "9");
        await Ticks(h, 3);
        Assert.Equal(TaskState.Executing, (await h.GetTaskAsync(t.Id)).State);                        // not completed by the RCS
        var open = await SessionOf(h, t);
        Assert.Equal(RcsSessionState.RcsCompleted, open.State); Assert.StartsWith("WAITING_BUSINESS", open.Note);
        await Assert.ThrowsAnyAsync<Exception>(() => Admin(h, s => s.CloseSessionAsync(open.Id, "x", "admin")));   // the WCS task has not ended

        await Operator(h, t.Id, SignalKind.DropConfirmed);
        await Ticks(h, 1);
        Assert.Equal(TaskState.Completed, (await h.GetTaskAsync(t.Id)).State);
        Assert.Equal(RcsSessionState.Closed, (await SessionOf(h, t)).State);
    }

    [Fact]
    public async Task A_session_at_a_PLC_station_stays_open_until_an_Admin_closes_it()
    {
        var (h, rcs) = await SetupAsync(); await using var _h = h; await using var _r = rcs;
        var t = await ExecutingAsync(h, "plc");
        await Operator(h, t.Id, SignalKind.PickConfirmed);
        rcs.SetStatus(t.RcsTaskCode!, "9");
        await h.Db(async db =>   // the source becomes a PLC station for this test
        {
            var source = await db.Locations.SingleAsync(l => l.Id == t.SourceLocationId);
            source.Configure(source.Name, source.RackCapacity, source.AllowedRackKind, source.Enabled, true, h.Clock.UtcNow);
            await db.SaveChangesAsync(); return 0;
        });
        await Operator(h, t.Id, SignalKind.DropConfirmed);
        await Ticks(h, 3);
        var s = await SessionOf(h, t);
        Assert.Equal(RcsSessionState.RcsCompleted, s.State); Assert.StartsWith("WAITING_PLC", s.Note);
        await Admin(h, x => x.CloseSessionAsync(s.Id, "PLC cycle checked on site", "admin"));
        Assert.Equal("admin", (await SessionOf(h, t)).ClosedBy);
    }

    [Fact]
    public async Task The_Simulator_gets_no_session_and_no_outbox_row()
    {
        await using var h = await Harness.CreateAsync(fixture);
        await h.SeedStandardAsync(bufferCapacity: 20); await h.StockAsync("F1", RackKind.Full, 5);
        var t = (await h.CreateTaskAsync("BP05", "F5", "sim")).Task;
        await h.AdvanceUntilAsync(t.Id, TaskState.Completed);
        Assert.Equal(0, await h.Db(db => db.RcsTaskSessions.CountAsync()));
        Assert.Equal(0, await h.Db(db => db.RcsContinueRequests.CountAsync()));
    }
}
