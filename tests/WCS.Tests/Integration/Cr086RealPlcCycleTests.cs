using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using WCS.Application.Abstractions;
using WCS.Application.Auth;
using WCS.Application.Config;
using WCS.Application.Plc;
using WCS.Application.RcsIntegration;
using WCS.Application.RealDispatch;
using WCS.Application.Routing;
using WCS.Domain.Common;
using WCS.Domain.Locations;
using WCS.Domain.Plc;
using WCS.Domain.Rcs;
using WCS.Domain.Routing;
using WCS.Domain.Users;
using WCS.Tests.Support;
using static WCS.Tests.Support.RoutingKit;

namespace WCS.Tests.Integration;

/// <summary>
/// CR-086 – the cycle with the PHYSICAL PLC path: the PLC runtime reads and writes registers (here the in-memory PLC of the test, standing for the device), the RCS API is a MOCK and the callbacks are played by
/// the test. It proves what WCS reads, writes and sends, and when; it proves NOTHING about a real PLC, RCS or AMR. Addresses, positions, methods and numbers are TEST data.
/// </summary>
[Collection("Database")]
public class Cr086RealPlcCycleTests(DatabaseFixture fixture)
{
    private const string Request = "PLC_MissionRequest", Ready = "PLC_ReaddyTranfer", Done = "PLC_MissionCompleted",
        Ask = "AGV_RequestTranfer", Left = "AGV_TranferCompleted", Feedback = "Mission_Feedback";
    private static readonly ActorInfo Admin = new(Guid.NewGuid(), "root", UserRole.Admin);

    private static RcsPlanDefinition Plan(string mode) => new("TESTTRIP",
        new("", "", "applyToAgv", "", "2", "release", ""), new("", "", "applyFromAgv", "", "4", "release", ""),
        Locations: new() { ["E1"] = new("E1", "00", "E1_1"), ["E2"] = new("E2", "00", "E2_1"), ["P1"] = new("P1", "00", "P1_1") },
        RealPlc: mode, AmrNumbers: new() { ["77"] = 2 });

    private sealed record Site(RoutingKit Kit, MockRcsServer Rcs) : IAsyncDisposable
    {
        public Harness H => Kit.H;
        public Task<T> With<T>(Func<IServiceProvider, Task<T>> f) => Kit.With(f);
        private IPlcRuntime Runtime => H.Services.GetRequiredService<IPlcRuntime>();
        private int _callbacks;

        /// <summary>The PLC changes a value; wait until the PLC worker has read it, then run one pass of the cycle.</summary>
        public async Task Plc(string station, string signal, int value)
        {
            H.Services.GetRequiredService<ISimulatorControl>().SetValue("PLC-T6", station, signal, PointValue.OfInt(value));
            for (var i = 0; i < 100; i++)
            {
                if (Runtime.Handler(station)?.Read(signal) is { Value: { } v } && Convert.ToInt32(v.Value) == value) { await Cycle(); return; }
                await Task.Delay(50);
            }
            Assert.Fail($"{station}/{signal} = {value} was not read");
        }
        public Task Cycle() => With<int>(async sp => { await sp.GetRequiredService<RealPlcCycle>().RunOnceAsync(); return 0; });
        public async Task<int> Register(string station, string signal) => Convert.ToInt32((await Runtime.ReadNowAsync("PLC-T6", station, signal)).Value?.Value ?? -1);
        public Task<RcsCallbackResult> Callback(string task, string method, string position) => With(sp => sp.GetRequiredService<RcsCallbackService>()
            .HandleAsync($$"""{"reqCode":"cb{{++_callbacks}}","method":"{{method}}","robotCode":"77","taskCode":"{{task}}","currentPositionCode":"{{position}}"}"""));
        public Task<TransportOrder?> Order() => H.Db(async db => await db.TransportOrders.AsNoTracking().OrderByDescending(o => o.CreatedAt).FirstOrDefaultAsync() is { } o ? await Kit.OrderAsync(o.Id) : null);
        public Task<List<PlcWriteRecord>> Writes() => H.Db(db => db.PlcWriteRecords.AsNoTracking().OrderBy(w => w.CreatedAt).ToListAsync());
        public async ValueTask DisposeAsync() { await Runtime.StopAsync(); await Kit.DisposeAsync(); await Rcs.DisposeAsync(); }
    }

    /// <summary>CR-088: the common configuration an Admin enters once: no position at all.</summary>
    private static RcsPlanDefinition Common() => new("TESTTRIP", new("", "", "applyToAgv", "", "2", "release", ""), new("", "", "applyFromAgv", "", "4", "release", ""), AmrNumbers: new() { ["77"] = 2 });
    private static RcsPlanDefinition Inherits(string mode) => new("", new("", "", "", "", "", "", ""), new("", "", "", "", "", "", ""), RealPlc: mode, UseCommon: true);

    private async Task<Site> SiteAsync(string mode = RealPlcModes.Live, bool common = false, int atE1 = 1)
    {
        var rcs = await MockRcsServer.StartAsync();
        var kit = await RoutingKit.CreateAsync(fixture, more: services => services.AddSingleton(WCS.Infrastructure.Plc.PlcCatalog.LoadEmbedded()),   // the product IO map, not the legacy test catalog
            extraConfig: new Dictionary<string, string?> { ["RouteEngine:RequireReceiveRequest"] = "true" });   // CR-079, as in operation
        var site = new Site(kit, rcs);
        await kit.H.Db(async db =>
        {
            var now = kit.H.Clock.UtcNow;
            foreach (var code in new[] { "E1", "E2" }) db.Locations.Add(new Location(code, code, LocationType.Station, 1, AllowedRackKind.Any, true, now));
            if (!await db.Locations.AnyAsync(x => x.Code == "P1")) db.Locations.Add(new Location("P1", "P1", LocationType.Buffer, 1, AllowedRackKind.Any, false, now));
            var c = new PlcConnection("PLC-T6", "PLC-T6", "10.0.0.1", now);
            c.Update("PLC-T6", "10.0.0.1", null, null, null, null, null, null, null, null, 100, true, "test", now);
            db.PlcConnections.Add(c);
            await db.SaveChangesAsync();
            var n = 0;
            foreach (var code in new[] { "E1", "E2" }) { var st = new PlcStation(code, "PLC-T6", ++n, now); st.Update(code, true, now); db.PlcStations.Add(st); }
            await db.SaveChangesAsync();
            var seq = 0;
            foreach (var (code, block) in new[] { ("E1", 0), ("E2", 1) })
                foreach (var (name, direction, address) in new[]
                {
                    (Request, PlcSignalDirection.PlcToSoftware, 1500), (Ready, PlcSignalDirection.PlcToSoftware, 1501), (Done, PlcSignalDirection.PlcToSoftware, 1502),
                    (Ask, PlcSignalDirection.SoftwareToPlc, 1600), (Left, PlcSignalDirection.SoftwareToPlc, 1600), (Feedback, PlcSignalDirection.SoftwareToPlc, 1601),
                })
                {
                    var p = new StationIoPoint("PLC-T6", code, ++seq, "Handshake", name, direction, PlcDataType.Int, $"D{address}", "test", now);
                    if (name is Ask or Left) p.ShareRegisterWith(name == Ask ? Left : Ask);
                    p.ConfigureAddress($"D{address + block * 10}", null, null, now); p.Approve("engineer", now); db.StationIoPoints.Add(p);
                }
            await db.SaveChangesAsync();
            return 0;
        });
        var (_, version) = await kit.CreateProcessAsync("T-REAL", RequestType.PickupRequest, RackKind.Full, ["E1"],
            new("s1", [Move("s1", 1, "Pickup", "Request", "Candidates", "done", [Dest(1, "E2"), Dest(2, "P1")]), Done()]));
        await kit.PublishAsync(version);
        if (atE1 > 0) await kit.H.StockAsync("E1", RackKind.Full, atE1);
        await site.With<int>(async sp => { await sp.GetRequiredService<ConnectionConfigService>().UpdateRcsAsync(
            new UpdateRcsCommand(true, new RcsSettings("MockRCS", "127.0.0.1", rcs.Port, "http://127.0.0.1", ConnectionOptions.AuthNone, null, 1500), null, false, null, false, "test")); return 0; });
        // CR-158: the AGV table (TEST data): robot 77 is AGV 2, robot 555 is AGV 1; a robot that is not listed is reported as 10
        await site.With(sp => sp.GetRequiredService<WCS.Application.RcsAgvs.RcsAgvService>().AddAsync(new("77", 2, "AGV2"), "test"));
        await site.With(sp => sp.GetRequiredService<WCS.Application.RcsAgvs.RcsAgvService>().AddAsync(new("555", 1, "AGV1"), "test"));
        if (common)
        {
            await Assert.ThrowsAsync<WCS.Application.Common.AppException>(() => site.With(sp => sp.GetRequiredService<RcsPlanService>().SaveAsync(Admin, "T-REAL", true, Inherits(mode))));   // no common configuration yet
            await site.With(sp => sp.GetRequiredService<RcsPlanService>().SaveAsync(Admin, "*", true, Common()));
            Assert.False(await site.With(sp => sp.GetRequiredService<RcsPlanService>().AnyEnabledAsync()));                              // by itself it runs nothing
        }
        await site.With(sp => sp.GetRequiredService<RcsPlanService>().SaveAsync(Admin, "T-REAL", true, common ? Inherits(mode) : Plan(mode)));
        kit.H.Services.GetRequiredService<IExecutionModeProvider>().Update(new ExecutionModeSnapshot(ExecutionMode.Real, true, false, null, kit.H.Clock.UtcNow, "t"));
        await kit.H.Services.GetRequiredService<IPlcRuntime>().StartAsync();
        foreach (var station in new[] { "E1", "E2" }) foreach (var signal in new[] { Request, Ready, Done }) await site.Plc(station, signal, 0);
        return site;
    }

    /// <summary>The station E2 asks for a rack (optional), E1 asks to have its rack taken away; the task is created on the RCS.</summary>
    private static async Task<(TransportOrder Order, string Task)> RequestedAsync(Site s, bool receive = true)
    {
        if (receive) await s.Plc("E2", Request, 2);
        await s.Plc("E1", Request, 1);
        await s.Kit.TickAsync();
        var order = (await s.Order())!;
        var leg = order.Legs.SingleOrDefault();
        Assert.True(leg?.AgvTaskCode is not null, $"{order.State} {order.StateReason} {leg?.StateReason}");
        return (order, leg!.AgvRequestCode);
    }

    [Fact]
    public async Task The_whole_cycle_reads_the_PLC_writes_the_AGV_registers_and_sends_each_continueTask_only_after_the_permission()
    {
        await using var s = await SiteAsync();
        var (order, task) = await RequestedAsync(s);
        Assert.StartsWith(PlcSignalHandshake.RealRequestKeyPrefix, order.RequestKey);
        Assert.Equal("E2", order.Legs.Single().DestinationLocationCode);
        await s.Cycle(); await s.Cycle();
        Assert.Equal(1, s.Rcs.Count("genAgvSchedulingTask"));                                   // a held request value makes one order
        Assert.Equal(0, await s.Register("E1", Feedback));                                       // no AMR yet

        await s.Callback(task, "applyToAgv", "E1_1"); await s.Cycle();
        Assert.Equal(1, await s.Register("E1", Ask));
        Assert.Equal(0, s.Rcs.Count("continueTask"));
        await s.Plc("E1", Ready, 1);
        Assert.Equal(1, s.Rcs.Count("continueTask"));
        Assert.Equal("2", s.Rcs.Bodies("continueTask")[0].RootElement.GetProperty("taskSeq").GetString());
        await s.Callback(task, "release", "E1_1"); await s.Cycle();
        Assert.Equal(3, await s.Register("E1", Left));
        await s.Plc("E1", Done, 2);
        Assert.NotNull((await s.Order())!.Legs.Single().PickConfirmedAt);

        await s.Callback(task, "ApplyFromAgv", "E2_1"); await s.Cycle();
        Assert.Equal(4, await s.Register("E2", Ask));
        await s.Plc("E2", Ready, 2);
        Assert.Equal(2, s.Rcs.Count("continueTask"));
        await s.Callback(task, "release", "E2_1"); await s.Cycle();
        Assert.Equal(6, await s.Register("E2", Left));
        await s.Plc("E2", Done, 2);
        var done = (await s.Order())!;
        Assert.Equal(OrderState.Completed, done.State);
        Assert.All(await s.Writes(), w => Assert.Equal(PlcWriteState.Sent, w.State));
        // CR-107 (as the test app): the cycle of each station ends with AGV_ = 0 and Mission_Feedback = 0, written by WCS
        foreach (var station in new[] { "E1", "E2" }) { Assert.Equal(0, await s.Register(station, Ask)); Assert.Equal(0, await s.Register(station, Feedback)); }
        Assert.Contains(await s.Writes(), w => w.Station == "E1" && w.Signal == Feedback && w.Value == 2);

        s.Rcs.TaskOf(task)!.Status = "9";                                                         // the RCS ends its task: the session closes by itself
        for (var i = 0; i < 4; i++) { s.H.Clock.Advance(TimeSpan.FromMinutes(1)); await s.H.TickAsync(); }
        Assert.Equal(RcsSessionState.Closed, (await s.H.Db(db => db.RcsTaskSessions.AsNoTracking().SingleAsync())).State);
    }

    /// <summary>
    /// CR-122 (as the sample code WCS-Test): E2 only asked to receive a rack (2), the order belongs to E1. When the AMR reaches E2, WCS writes Mission_Feedback = the AMR number together with
    /// AGV_RequestTranfer = 4, exactly as at the requesting station; the cycle still ends with 0 / 0.
    /// CR-154 (owner 2026-12-13, changes CR-122): E2 gets Mission_Feedback = the AMR number as soon as the RCS has named the AMR, before the AMR reaches E2; AGV_RequestTranfer still waits for the door.
    /// </summary>
    [Fact]
    public async Task CR122_CR154_a_station_that_did_not_make_the_request_gets_the_AMR_number_as_soon_as_the_RCS_names_the_AMR_and_AGV_at_the_door()
    {
        await using var s = await SiteAsync();
        var (_, task) = await RequestedAsync(s);
        await s.Callback(task, "applyToAgv", "E1_1"); await s.Cycle();
        Assert.Equal(1, await s.Register("E1", Ask));
        Assert.Equal(2, await s.Register("E1", Feedback));                                      // robot 77 is AMR 2
        Assert.Equal(2, await s.Register("E2", Feedback));                                      // CR-154: the receiving station is told at once, the AMR is far from its door
        Assert.Equal(0, await s.Register("E2", Ask));                                            // AGV_RequestTranfer waits for the door
        await s.Plc("E1", Ready, 1);
        await s.Callback(task, "release", "E1_1"); await s.Cycle();
        await s.Plc("E1", Done, 2);
        Assert.DoesNotContain(await s.Writes(), w => w.Station == "E2" && w.Signal == Ask);      // the AMR has not reached E2: no AGV_ written there

        await s.Callback(task, "applyFromAgv", "E2_1"); await s.Cycle();
        Assert.Equal(4, await s.Register("E2", Ask));
        Assert.Equal(2, await s.Register("E2", Feedback));                                      // CR-122: the AMR number at the receiving station
        Assert.True(await HasEvent(s, "RCS_PLAN_FEEDBACK"));
        await s.Plc("E2", Ready, 2);
        await s.Callback(task, "release", "E2_1"); await s.Cycle();
        Assert.Equal(6, await s.Register("E2", Left));
        await s.Plc("E2", Done, 2);
        Assert.Equal(OrderState.Completed, (await s.Order())!.State);
        foreach (var station in new[] { "E1", "E2" }) { Assert.Equal(0, await s.Register(station, Ask)); Assert.Equal(0, await s.Register(station, Feedback)); }
        Assert.All(await s.Writes(), w => Assert.Equal(PlcWriteState.Sent, w.State));
    }

    /// <summary>CR-154: the receiving station was told the AMR early; when the order ends before the AMR reaches its door (cancelled), the station is cleared (Mission_Feedback = 0) and no AGV_ was ever written there.</summary>
    [Fact]
    public async Task CR154_a_receiving_station_told_early_is_cleared_when_the_order_is_cancelled_before_the_AMR_comes()
    {
        await using var s = await SiteAsync();
        var (order, task) = await RequestedAsync(s);
        await s.Callback(task, "applyToAgv", "E1_1"); await s.Cycle();
        Assert.Equal(2, await s.Register("E2", Feedback));                                      // told as soon as the RCS named the AMR
        await s.H.Db(async db => await db.Database.ExecuteSqlRawAsync("UPDATE transport_orders SET \"State\" = 'Cancelled'"));   // as the test of the old feedback: the order ended
        await s.Cycle(); await s.Cycle();
        Assert.Equal(0, await s.Register("E2", Feedback));                                      // the order ended: the station is cleared
        Assert.DoesNotContain(await s.Writes(), w => w.Station == "E2" && w.Signal == Ask);      // the AMR never reached its door
    }

    [Fact]
    public async Task CR164_a_station_whose_order_the_RCS_refused_keeps_Mission_Feedback_10_without_flipping_and_the_answer_of_the_RCS_is_recorded()
    {
        await using var s = await SiteAsync();
        s.Rcs.NextCreateCode = "1";
        await s.Plc("E2", Request, 2); await s.Plc("E1", Request, 1); await s.Kit.TickAsync();
        Assert.Equal(OrderState.Failed, (await s.Order())!.State);
        for (var i = 0; i < 6; i++) await s.Cycle();
        Assert.Equal(10, await s.Register("E1", Feedback));
        Assert.Equal([10], (await s.Writes()).Where(w => w.Station == "E1" && w.Signal == Feedback).Select(w => w.Value));   // written once, never 10 / 0 / 10
        var detail = await s.H.Db(db => db.RoutingEvents.Where(x => x.Kind == "LEG_REJECTED").Select(x => x.Detail).SingleAsync());
        Assert.Contains("position is locked by another task", detail);
    }

    [Fact]
    public async Task CR164_a_station_with_an_old_failed_order_that_now_receives_a_rack_shows_the_AMR_number_without_flipping()
    {
        await using var s = await SiteAsync();
        s.Rcs.NextCreateCode = "1";
        await s.Plc("E1", Request, 1); await s.Kit.TickAsync();
        var failed = (await s.Order())!;
        Assert.Equal(OrderState.Failed, failed.State);
        await s.Plc("E1", Request, 0); s.H.Clock.Advance(TimeSpan.FromSeconds(10)); await s.Cycle();
        await s.Plc("E2", Request, 2); await s.Plc("E1", Request, 1); await s.Kit.TickAsync();
        var order = await s.H.Db(db => db.TransportOrders.AsNoTracking().SingleAsync(x => x.Id != failed.Id));
        var task = await s.H.Db(db => db.TransportLegs.AsNoTracking().Where(l => l.OrderId == order.Id).Select(l => l.AgvRequestCode).SingleAsync());
        // TEST ONLY: E2 still points at the old failed order (as a station does that made a request before)
        await s.H.Db(async db => await db.Database.ExecuteSqlRawAsync("UPDATE plc_signal_memory SET \"OrderId\" = {0} WHERE \"Station\" = 'E2'", failed.Id));
        await s.Callback(task, "applyToAgv", "E1_1");
        for (var i = 0; i < 6; i++) await s.Cycle();
        Assert.Equal(2, await s.Register("E2", Feedback));
        Assert.Equal([2], (await s.Writes()).Where(w => w.Station == "E2" && w.Signal == Feedback && w.OrderId == order.Id).Select(w => w.Value));
        Assert.DoesNotContain(await s.Writes(), w => w.Station == "E2" && w.Signal == Feedback && w.Value == 10);
    }

    [Fact]
    public async Task A_process_on_the_common_configuration_runs_with_positions_taken_from_the_location_codes()
    {
        await using var s = await SiteAsync(common: true);
        var (_, task) = await RequestedAsync(s, receive: false);                                   // E1 -> the buffer P1
        var create = s.Rcs.Bodies("genAgvSchedulingTask").Single().RootElement;
        Assert.Equal("TESTTRIP", create.GetProperty("taskTyp").GetString());
        Assert.False(create.TryGetProperty("agvCode", out _));                                    // CR-092: no code on the process = the RCS chooses
        Assert.Equal(["E1:00", "P1:00"], create.GetProperty("positionCodePath").EnumerateArray().Select(p => p.GetProperty("positionCode").GetString() + ":" + p.GetProperty("type").GetString()));
        await s.Callback(task, "applyToAgv", "E1_1"); await s.Plc("E1", Ready, 1);
        Assert.Equal(1, s.Rcs.Count("continueTask"));
        // the common configuration is not changed under a running order
        var busy = await Assert.ThrowsAsync<WCS.Application.Common.AppException>(() => s.With(sp => sp.GetRequiredService<RcsPlanService>().SaveAsync(Admin, "*", false, Common())));
        Assert.Equal("RCS_PLAN_IN_USE", busy.Code);
        await s.Callback(task, "release", "E1_1"); await s.Cycle(); await s.Plc("E1", Done, 2);
        await s.Callback(task, "applyFromAgv", "P1_1");                                            // no PLC at the buffer: on at once
        Assert.Equal(2, s.Rcs.Count("continueTask"));
        await s.Callback(task, "release", "P1_1"); await s.Cycle();
        Assert.Equal(OrderState.Completed, (await s.Order())!.State);
        var listed = await s.With(sp => sp.GetRequiredService<RcsPlanService>().ListAsync());
        Assert.Equal("T-REAL", Assert.Single(listed).ProcessCode);
    }

    // ------------------------------------------------------------------ CR-101 / CR-100
    private Task<IReadOnlyList<PendingPlcRequest>> Pending(Site s) => s.With(sp => sp.GetRequiredService<RcsPlanService>().PendingRequestsAsync());
    private static Task<int> Orders(Site s) => s.H.Db(db => db.TransportOrders.CountAsync());
    private static async Task<string> Note(Site s) => (await s.H.Db(db => db.PlcSignalMemory.AsNoTracking().SingleAsync(x => x.Station == "E1" && x.Signal == Request))).Note ?? "";
    private static async Task Raise(Site s, int afterSeconds) { await s.Plc("E1", Request, 0); s.H.Clock.Advance(TimeSpan.FromSeconds(afterSeconds)); await s.Plc("E1", Request, 1); await s.Kit.TickAsync(); }

    [Fact]
    public async Task A_station_with_an_unfinished_order_gets_no_second_one_and_a_bouncing_signal_is_not_counted()
    {
        await using var s = await SiteAsync();
        await Switch(s, "E2", false); await Switch(s, "P1", false);                                   // no destination: the order waits, nothing is on the way
        await s.Plc("E1", Request, 1); await s.Kit.TickAsync();
        Assert.Equal(1, await Orders(s));
        await Raise(s, 3);
        Assert.StartsWith("REQUEST_BOUNCE_DEFERRED", await Note(s));   // CR-135: not dropped, it waits
        await Raise(s, 10);
        Assert.StartsWith("STATION_REQUEST_OPEN", await Note(s));
        Assert.Equal(1, await Orders(s));
        Assert.Empty(await Pending(s));
        // the order ends: the dropped request is not created by itself
        var order = (await s.Order())!;
        await s.With(async sp => { await sp.GetRequiredService<IRouteEngine>().CancelAsync(order.Id, "test", "root"); return 0; });
        s.H.Clock.Advance(TimeSpan.FromSeconds(30)); await s.Cycle(); await s.Cycle(); await s.Kit.TickAsync();
        Assert.Equal(1, await Orders(s));
        await Raise(s, 10);                                                                          // a new activation after a cancelled order creates one
        Assert.Equal(2, await Orders(s));
    }

    // ------------------------------------------------------------------ CR-135 (project owner: proposals 1, 2 and 3)
    private static Task FailAsync(Site s, Guid id) => s.With<int>(async sp =>
    {
        await sp.GetRequiredService<IUnitOfWork>().ExecuteAsync(async t =>
        {
            (await sp.GetRequiredService<IRoutingRepository>().GetOrderAsync(id, t))!.TransitionTo(OrderState.Failed, "test failure", WaitKind.None, sp.GetRequiredService<IClock>().UtcNow);
            return 0;
        });
        return 0;
    });

    [Fact]
    public async Task CR135_a_bounced_request_waits_for_the_bounce_time_and_is_then_looked_at_or_cleared_when_the_signal_drops()
    {
        await using var s = await SiteAsync();
        await Switch(s, "E2", false); await Switch(s, "P1", false);
        await s.Plc("E1", Request, 1); await s.Kit.TickAsync();
        await Raise(s, 3);
        Assert.StartsWith("REQUEST_BOUNCE_DEFERRED", await Note(s));
        await s.Cycle(); Assert.StartsWith("REQUEST_BOUNCE_DEFERRED", await Note(s));                 // the bounce time has not passed
        s.H.Clock.Advance(TimeSpan.FromSeconds(10)); await s.Cycle(); await s.Kit.TickAsync();
        Assert.StartsWith("STATION_REQUEST_OPEN", await Note(s));                                    // after the time it is judged like any request
        await Raise(s, 3);
        Assert.StartsWith("REQUEST_BOUNCE_DEFERRED", await Note(s));
        await s.Plc("E1", Request, 0);
        Assert.Equal("", await Note(s));                                                             // the signal dropped: the waiting request is gone
        Assert.Equal(1, await Orders(s));
    }

    [Fact]
    public async Task CR135_a_failed_order_whose_station_still_asks_is_created_again_after_a_wait_and_only_a_few_times_never_a_cancelled_one()
    {
        await using var s = await SiteAsync();
        await Switch(s, "E2", false); await Switch(s, "P1", false);
        await s.Plc("E1", Request, 1); await s.Kit.TickAsync();
        await FailAsync(s, (await s.Order())!.Id);
        s.H.Clock.Advance(TimeSpan.FromSeconds(5)); await s.Cycle(); await s.Cycle(); await s.Kit.TickAsync();
        Assert.Equal(1, await Orders(s));                                                            // not yet: WCS waits after a failure
        s.H.Clock.Advance(TimeSpan.FromSeconds(40)); await s.Cycle(); await s.Cycle(); await s.Kit.TickAsync();
        Assert.Equal(2, await Orders(s));                                                            // the station still asks: created again
        await FailAsync(s, (await s.Order())!.Id);
        s.H.Clock.Advance(TimeSpan.FromSeconds(40)); await s.Cycle(); await s.Cycle(); await s.Kit.TickAsync();
        Assert.Equal(3, await Orders(s));
        await FailAsync(s, (await s.Order())!.Id);
        s.H.Clock.Advance(TimeSpan.FromSeconds(40)); await s.Cycle(); await s.Cycle(); await s.Kit.TickAsync();
        Assert.Equal(3, await Orders(s));                                                            // the allowance (2) is used: a person decides
        Assert.Equal("E1", Assert.Single(await Pending(s)).Station);
        var events = await s.H.Db(db => db.RoutingEvents.AsNoTracking().Where(e => e.Kind == "ORDER_AUTO_RECREATED").CountAsync());
        Assert.Equal(2, events);
    }

    [Fact]
    public async Task CR135_a_cancelled_order_is_never_created_again_by_WCS()
    {
        await using var s = await SiteAsync();
        await Switch(s, "E2", false); await Switch(s, "P1", false);
        await s.Plc("E1", Request, 1); await s.Kit.TickAsync();
        await s.With(async sp => { await sp.GetRequiredService<IRouteEngine>().CancelAsync((await s.Order())!.Id, "test", "root"); return 0; });
        s.H.Clock.Advance(TimeSpan.FromSeconds(120)); await s.Cycle(); await s.Cycle(); await s.Kit.TickAsync();
        Assert.Equal(1, await Orders(s));
        Assert.Single(await Pending(s));
    }

    [Fact]
    public async Task CR135_a_clean_station_with_a_stale_output_is_cleared_once_and_a_station_in_the_middle_of_an_order_is_left_alone()
    {
        await using (var s = await SiteAsync())
        {
            var sim = s.H.Services.GetRequiredService<ISimulatorControl>();
            sim.SetValue("PLC-T6", "E1", Ask, PointValue.OfInt(4)); sim.SetValue("PLC-T6", "E1", Feedback, PointValue.OfInt(2));
            s.H.Services.GetRequiredService<PlcActivationState>().Lost("E1");                         // as after a restart or a lost link
            await s.Plc("E1", Request, 0);                                                           // WCS reads the station: nothing runs, so the old values are cleared
            var dbg = string.Join(";", (await s.Writes()).Select(w => $"{w.Signal}={w.Value}/{w.State}/{w.Detail}"));
            Assert.True(await s.Register("E1", Ask) == 0, "writes: " + dbg); Assert.Equal(0, await s.Register("E1", Feedback));
            Assert.Equal(2, (await s.Writes()).Count(w => w.OrderId == Guid.Empty && w.Value == 0));
            await s.Cycle(); await s.Cycle();
            Assert.Equal(2, (await s.Writes()).Count(w => w.OrderId == Guid.Empty));                 // once per start / reconnect, not every cycle
        }
        await using (var s = await SiteAsync())
        {
            await Switch(s, "E2", false); await Switch(s, "P1", false);
            s.H.Services.GetRequiredService<ISimulatorControl>().SetValue("PLC-T6", "E1", Ask, PointValue.OfInt(4));
            await s.Plc("E1", Request, 1); await s.Kit.TickAsync();                                  // an order stands at E1
            Assert.Equal(4, await s.Register("E1", Ask));
            Assert.DoesNotContain(await s.Writes(), w => w.OrderId == Guid.Empty);
        }
    }

    private async Task<(Site Site, string Task)> PickedAsync()
    {
        var s = await SiteAsync();
        await s.H.StockAsync("P1", RackKind.Full, 1);
        var (_, version) = await s.Kit.CreateProcessAsync("T-DEL", RequestType.DeliveryRequest, RackKind.Full, ["E1"],
            new("s1", [Move("s1", 1, "Delivery", "Candidates", "Request", "done", [Src(1, "P1")]), Done()]));
        await s.Kit.PublishAsync(version);
        await s.With(sp => sp.GetRequiredService<RcsPlanService>().SaveAsync(Admin, "T-DEL", true, Plan(RealPlcModes.Live)));
        var (_, task) = await RequestedAsync(s);                                                    // E1 -> E2, running on the RCS
        await s.Callback(task, "applyToAgv", "E1_1"); await s.Cycle(); await s.Plc("E1", Ready, 1);
        await s.Callback(task, "release", "E1_1"); await s.Cycle(); await s.Plc("E1", Done, 2);   // the rack is picked at E1; the order is not finished (the drop at E2 is still to come)
        Assert.NotEqual(OrderState.Completed, (await s.Order())!.State);
        return (s, task);
    }

    /// <summary>
    /// CR-132 (project owner, 2026-12-06): a station does not wait for WCS to finish the order. Once the rack was taken from E1, a new request of E1 is a real new request: asking to receive a rack (2)
    /// makes its own order at once (the case of A2 of 2026-12-06), and a new rack to take away (1) too.
    /// </summary>
    [Fact]
    public async Task CR132_a_new_request_of_a_station_is_taken_once_its_part_of_the_unfinished_order_is_over()
    {
        var (s, _) = await PickedAsync();
        await using var _s = s;
        await s.Plc("E1", Request, 0); s.H.Clock.Advance(TimeSpan.FromSeconds(10)); await s.Plc("E1", Request, 2); await s.Kit.TickAsync();   // E1 asks to receive a rack
        Assert.Equal(2, await Orders(s));
        var second = await s.H.Db(db => db.TransportOrders.AsNoTracking().OrderByDescending(o => o.CreatedAt).FirstAsync());
        Assert.EndsWith("-2", second.RequestKey); Assert.Equal("T-DEL", second.ProcessCode);
    }

    [Fact]
    public async Task CR132_a_new_rack_to_take_away_is_taken_once_the_rack_of_the_unfinished_order_was_picked()
    {
        var (s, _) = await PickedAsync();
        await using var _s = s;
        await s.Plc("E1", Request, 0); s.H.Clock.Advance(TimeSpan.FromSeconds(10)); await s.H.StockAsync("E1", RackKind.Full, 1); await s.Plc("E1", Request, 1); await s.Kit.TickAsync();   // a new rack at E1
        var orders = await s.H.Db(db => db.TransportOrders.AsNoTracking().OrderBy(o => o.CreatedAt).Select(o => o.RequestKey).ToListAsync());
        Assert.Equal(2, orders.Count);
        Assert.EndsWith("-1", orders[1]);
    }

    /// <summary>CR-132: a request of the same kind while the rack of the station is not taken yet is still the same request: dropped as before.</summary>
    [Fact]
    public async Task CR132_a_request_before_the_station_part_is_over_is_not_taken()
    {
        await using var s = await SiteAsync();
        await Switch(s, "E2", false); await Switch(s, "P1", false);                                   // the order waits, nothing is on the way
        await s.Plc("E1", Request, 1); await s.Kit.TickAsync();
        await Raise(s, 10);
        Assert.StartsWith("STATION_REQUEST_OPEN", await Note(s));
        Assert.Equal(1, await Orders(s));
    }

    /// <summary>
    /// CR-131: a request of the OTHER kind while the station's order has not reached it yet is kept and served as soon as that order ends (here: the waiting order is withdrawn because the station
    /// now asks for something else).
    /// </summary>
    [Fact]
    public async Task CR131_a_request_of_the_other_kind_is_kept_while_the_order_of_the_station_is_open()
    {
        await using var s = await SiteAsync();
        await s.H.StockAsync("P1", RackKind.Full, 1);
        var (_, version) = await s.Kit.CreateProcessAsync("T-DEL", RequestType.DeliveryRequest, RackKind.Full, ["E1"],
            new("s1", [Move("s1", 1, "Delivery", "Candidates", "Request", "done", [Src(1, "P1")]), Done()]));
        await s.Kit.PublishAsync(version);
        await s.With(sp => sp.GetRequiredService<RcsPlanService>().SaveAsync(Admin, "T-DEL", true, Plan(RealPlcModes.Live)));
        await Switch(s, "E2", false); await Switch(s, "P1", false);
        await s.Plc("E1", Request, 1); await s.Kit.TickAsync();
        Assert.Equal(1, await Orders(s));
        await Switch(s, "P1", true);
        await s.Plc("E1", Request, 2);                                                                // the station asks for the other kind; its first order has not reached it
        await s.Cycle();
        Assert.StartsWith("STATION_REQUEST_DEFERRED", await Note(s));
        Assert.Equal(1, await Orders(s));
        s.H.Clock.Advance(TimeSpan.FromSeconds(30)); await s.Cycle(); await s.Cycle(); await s.Kit.TickAsync();
        Assert.Equal(2, await Orders(s));                                                              // the first order ended, the kept request became its own order
        Assert.EndsWith("-2", (await s.H.Db(db => db.TransportOrders.AsNoTracking().OrderByDescending(o => o.CreatedAt).FirstAsync())).RequestKey);
    }

    /// <summary>
    /// CR-133 (the order 4bd5f789 of 2026-12-06): a delivery order of a station that still says 2 is NOT withdrawn while it waits (the withdraw rule looked only at "not 1"). It is withdrawn when the station
    /// really stops asking (0).
    /// </summary>
    [Fact]
    public async Task CR133_a_waiting_delivery_order_is_not_withdrawn_while_its_station_still_asks_and_is_when_it_stops()
    {
        await using var s = await SiteAsync();
        var (_, version) = await s.Kit.CreateProcessAsync("T-DEL", RequestType.DeliveryRequest, RackKind.Full, ["E1"],
            new("s1", [Move("s1", 1, "Delivery", "Candidates", "Request", "done", [Src(1, "P1")]), Done()]));
        await s.Kit.PublishAsync(version);
        await s.With(sp => sp.GetRequiredService<RcsPlanService>().SaveAsync(Admin, "T-DEL", true, Plan(RealPlcModes.Live)));
        await Switch(s, "P1", false);                                                                // no source: the delivery order waits
        await s.Plc("E1", Request, 2); await s.Kit.TickAsync();
        Assert.Equal(1, await Orders(s));
        s.H.Clock.Advance(TimeSpan.FromSeconds(30)); await s.Cycle(); await s.Cycle();
        Assert.False((await s.Order())!.IsTerminal);                                                 // E1 still asks: the order stays
        await s.Plc("E1", Request, 0); s.H.Clock.Advance(TimeSpan.FromSeconds(30)); await s.Cycle(); await s.Cycle();
        Assert.Equal(OrderState.Cancelled, (await s.Order())!.State);                                // E1 stopped asking
    }

    [Fact]
    public async Task A_held_request_of_a_cancelled_order_waits_for_an_Admin_who_creates_it_again_or_refuses()
    {
        await using var s = await SiteAsync();
        await Switch(s, "E2", false); await Switch(s, "P1", false);                                   // no destination: the order waits, nothing is on the way
        await s.Plc("E1", Request, 1); await s.Kit.TickAsync();
        Task Cancel(Guid id) => s.With(async sp => { await sp.GetRequiredService<IRouteEngine>().CancelAsync(id, "test", "root"); return 0; });
        await Cancel((await s.Order())!.Id);
        s.H.Clock.Advance(TimeSpan.FromSeconds(10)); await s.Cycle(); await s.Cycle(); await s.Kit.TickAsync();
        Assert.Equal(1, await Orders(s));
        Assert.Equal("E1", Assert.Single(await Pending(s)).Station);
        await s.With<int>(async sp => { await sp.GetRequiredService<RcsPlanService>().AcceptRequestAgainAsync(Admin, "E1"); return 0; });
        await s.Cycle(); await s.Kit.TickAsync();
        Assert.Equal(2, await Orders(s)); Assert.Empty(await Pending(s));
        await Cancel((await s.Order())!.Id);
        Assert.Single(await Pending(s));
        await s.With<int>(async sp => { await sp.GetRequiredService<RcsPlanService>().DismissRequestAsync(Admin, "E1"); return 0; });
        s.H.Clock.Advance(TimeSpan.FromSeconds(10)); await s.Cycle(); await s.Kit.TickAsync();
        Assert.Empty(await Pending(s)); Assert.Equal(2, await Orders(s));
        await Assert.ThrowsAsync<WCS.Application.Common.AppException>(() => s.With<int>(async sp => { await sp.GetRequiredService<RcsPlanService>().DismissRequestAsync(Admin, "E1"); return 0; }));
    }

    [Fact]
    public async Task CR123_an_Operator_creates_a_cancelled_order_again_from_its_detail_while_the_station_holds_the_request()
    {
        await using var s = await SiteAsync();
        var op = new ActorInfo(Guid.NewGuid(), "op1", UserRole.Operator);
        await Switch(s, "E2", false); await Switch(s, "P1", false);                                   // no destination: the order waits, nothing is on the way
        await s.Plc("E1", Request, 1); await s.Kit.TickAsync();
        var first = (await s.Order())!;
        Task<string?> At(Guid id) => s.With(sp => s.H.Services.GetRequiredService<IUnitOfWork>().ExecuteAsync(t => sp.GetRequiredService<RcsPlanService>().RecreatableAtAsync(id, t)));
        Task<string> Recreate(Guid id) => s.With(sp => sp.GetRequiredService<RcsPlanService>().RecreateOrderAsync(op, id));
        Assert.Null(await At(first.Id));                                                               // running: not offered
        Assert.Equal("ORDER_NOT_RECREATABLE", (await Assert.ThrowsAsync<WCS.Application.Common.AppException>(() => Recreate(first.Id))).Code);
        await s.With(async sp => { await sp.GetRequiredService<IRouteEngine>().CancelAsync(first.Id, "test", "root"); return 0; });
        s.H.Clock.Advance(TimeSpan.FromSeconds(10)); await s.Cycle(); await s.Kit.TickAsync();
        Assert.Equal(1, await Orders(s));                                                              // never by itself
        Assert.Equal("E1", await At(first.Id));
        Assert.Equal("E1", await Recreate(first.Id));
        await s.Cycle(); await s.Kit.TickAsync();
        Assert.Equal(2, await Orders(s));
        Assert.Equal(OrderState.Cancelled, (await s.Kit.OrderAsync(first.Id)).State);                // the old order keeps its state and history
        Assert.True(await HasEvent(s, "ORDER_RECREATE_REQUESTED"));
        Assert.Equal(1, await s.H.Db(db => db.AuditLog.CountAsync(a => a.Action == "ROUTING_ORDER_RECREATE" && a.Actor == "op1")));
        Assert.Null(await At(first.Id));                                                               // taken: not offered twice

        // an order that waits for a person (reconciliation) is never created again
        var second = (await s.Order())!;
        await s.With(async sp => { await sp.GetRequiredService<IRouteEngine>().AbortPlannedAsync(second.Id, false, "test", "root"); return 0; });
        Assert.Equal(OrderState.ReconciliationRequired, (await s.Kit.OrderAsync(second.Id)).State);
        Assert.Null(await At(second.Id));
        Assert.Equal("ORDER_NOT_RECREATABLE", (await Assert.ThrowsAsync<WCS.Application.Common.AppException>(() => Recreate(second.Id))).Code);
    }

    [Fact]
    public async Task Only_the_newest_value_of_a_register_is_written_and_an_old_feedback_of_an_ended_order_is_not()
    {
        await using var s = await SiteAsync();
        var (order, _) = await RequestedAsync(s);
        await s.Cycle();
        await s.H.Db(async db =>
        {
            var now = s.H.Clock.UtcNow;
            db.PlcWriteRecords.RemoveRange(db.PlcWriteRecords);
            db.PlcWriteRecords.Add(new PlcWriteRecord("E2", Ask, 4, order.Id, false, now.AddSeconds(-5)));
            db.PlcWriteRecords.Add(new PlcWriteRecord("E2", Left, 6, order.Id, false, now.AddSeconds(-4)));
            await db.SaveChangesAsync(); return 0;
        });
        await s.Cycle(); await s.Cycle();
        var writes = await s.Writes();
        Assert.Equal(PlcWriteState.Cancelled, writes.Single(w => w.Value == 4).State);              // the same register: the newer one replaces it
        Assert.Equal(PlcWriteState.Sent, writes.Single(w => w.Value == 6).State);
        await s.H.Db(async db => await db.Database.ExecuteSqlRawAsync("UPDATE transport_orders SET \"State\" = 'Cancelled'"));
        await s.H.Db(async db => { db.PlcWriteRecords.RemoveRange(db.PlcWriteRecords); db.PlcWriteRecords.Add(new PlcWriteRecord("E2", Feedback, 3, order.Id, false, s.H.Clock.UtcNow.AddSeconds(-60))); await db.SaveChangesAsync(); return 0; });
        await s.Cycle();
        Assert.Equal(PlcWriteState.Cancelled, (await s.Writes()).Single(w => w.Station == "E2" && w.Value == 3).State);
    }

    // ------------------------------------------------------------------ CR-098 / CR-158: the AMR number is written as soon as the RCS gives the task to an AMR; the number comes from the AGV table
    [Fact]
    public async Task Mission_Feedback_follows_the_AMR_of_an_executing_task_and_the_number_comes_from_the_AGV_table()
    {
        await using var s = await SiteAsync(common: true);
        var (_, task) = await RequestedAsync(s, receive: false);
        s.Rcs.Assign(task, "555");                                                                    // queued with an AMR: not at work yet
        s.H.Clock.Advance(TimeSpan.FromSeconds(3)); await s.Cycle();
        Assert.Equal(0, await s.Register("E1", Feedback));
        s.Rcs.SetStatus(task, "2");
        s.H.Clock.Advance(TimeSpan.FromSeconds(3)); await s.Cycle(); await s.Cycle();
        Assert.Equal(1, await s.Register("E1", Feedback));                                            // robot 555 is AGV 1 in the table
        Assert.Equal("555", (await s.Order())!.Legs.Single().RobotCode);
        Assert.Equal(0, await s.Register("E1", Ask));                                                 // nothing else moves
        Task<int> Number(string robot) => s.With(sp => sp.GetRequiredService<WCS.Application.Abstractions.IUnitOfWork>().ExecuteAsync(t => sp.GetRequiredService<RcsPlanService>().AmrNumberAsync("T-REAL", robot, t)));
        Assert.Equal(1, await Number("555"));
        Assert.Equal(2, await Number("77"));
        Assert.Equal(10, await Number("888"));                                                         // CR-158: not in the table - 10 (error), never numbered by WCS itself
        Assert.Equal(10, await Number("888"));
        Assert.Equal(10, await Number(""));
        Assert.Empty(await s.With(sp => sp.GetRequiredService<WCS.Application.RcsAgvs.RcsAgvService>().ListAsync()) is var list ? list.Where(x => x.RobotCode == "888") : []);   // nothing was added by the lookup
    }

    // ------------------------------------------------------------------ CR-097: switching a point off, and taking a request again
    private static Task Switch(Site s, string code, bool on) => s.With(sp => sp.GetRequiredService<WCS.Application.Config.OperationalConfigService>().SetLocationEnabledAsync(code, on));

    [Fact]
    public async Task A_switched_off_destination_is_skipped_and_a_switched_off_station_is_served_only_when_it_is_on_again()
    {
        await using var s = await SiteAsync();
        await Switch(s, "E1", false); await Switch(s, "E2", false);
        await s.Plc("E1", Request, 1);
        Assert.Null(await s.Order());
        Assert.Contains("LOCATION_DISABLED", (await s.H.Db(db => db.PlcSignalMemory.AsNoTracking().SingleAsync(x => x.Station == "E1" && x.Signal == Request))).Note);
        await Switch(s, "E1", true);
        await s.Cycle(); await s.Kit.TickAsync();
        var order = (await s.Order())!;
        Assert.Equal("P1", order.Legs.Single().DestinationLocationCode);                              // E2 is off: the next point the process allows
        var busy = await Assert.ThrowsAsync<WCS.Application.Common.AppException>(() => Switch(s, "P1", false));
        Assert.Equal("LOCATION_HAS_RESERVATION", busy.Code);                                         // a rack is on its way there
    }

    [Fact]
    public async Task An_Admin_takes_a_standing_request_again_and_never_while_its_order_runs()
    {
        await using var s = await SiteAsync();
        Task Accept(string station, ActorInfo? who = null) => s.With<int>(async sp => { await sp.GetRequiredService<RcsPlanService>().AcceptRequestAgainAsync(who ?? Admin, station); return 0; });
        async Task<string> Refused(string station) => (await Assert.ThrowsAsync<WCS.Application.Common.AppException>(() => Accept(station))).Code;
        Assert.Equal("PLC_SIGNAL_ZERO", await Refused("E1"));
        Assert.Equal("PLC_SIGNAL_NOT_SEEN", await Refused("Z9"));
        await Switch(s, "E1", false); await s.Plc("E1", Request, 1);
        await s.H.Db(async db => await db.Database.ExecuteSqlRawAsync("UPDATE plc_signal_memory SET \"Handled\" = TRUE, \"Note\" = NULL WHERE \"Station\" = 'E1' AND \"Signal\" = 'PLC_MissionRequest'"));   // as a value seen before the station was watched
        await Switch(s, "E1", true); await s.Cycle(); await s.Cycle();
        Assert.Null(await s.Order());                                                                // an old value is not taken by itself
        await Assert.ThrowsAsync<WCS.Application.Common.AppException>(() => Accept("E1", new(Guid.NewGuid(), "op", UserRole.Operator)));
        await Accept("e1"); await s.Cycle(); await s.Kit.TickAsync();
        Assert.Equal(1, s.Rcs.Count("genAgvSchedulingTask"));
        Assert.Equal("PLC_SIGNAL_ORDER_RUNNING", await Refused("E1"));
        await s.Cycle(); await s.Kit.TickAsync();
        Assert.Equal(1, s.Rcs.Count("genAgvSchedulingTask"));
    }

    // ------------------------------------------------------------------ CR-094: the method says whether the AMR goes in or came out
    [Fact]
    public async Task A_callback_with_another_position_is_taken_by_its_method_unless_it_names_the_other_stop()
    {
        await using var s = await SiteAsync();
        var (_, task) = await RequestedAsync(s);                                                   // E1 -> E2

        await s.Callback(task, "applyToAgv", "E2_1"); await s.Cycle();                              // names the other stop: recorded only
        await s.Callback(task, "release", "AREA7"); await s.Cycle();                                // the AMR was not released into a station: recorded only
        Assert.Equal(0, await s.Register("E1", Ask));
        await s.Callback(task, "applyToAgv", "AREA7"); await s.Cycle();                             // by its method: at the pick station
        Assert.Equal(1, await s.Register("E1", Ask));
        await s.Plc("E1", Ready, 1);
        Assert.Equal(1, s.Rcs.Count("continueTask"));
        await s.Callback(task, "release", "E2_1"); await s.Cycle();                                 // the drop's point: not the AMR leaving E1
        Assert.Equal(0, await s.Register("E1", Left));
        await s.Callback(task, "Release", "AREA8"); await s.Cycle();
        Assert.Equal(3, await s.Register("E1", Left));
        await s.Plc("E1", Done, 2);

        await s.Callback(task, "ApplyFromAgv", "AREA9"); await s.Cycle();
        Assert.Equal(4, await s.Register("E2", Ask));
        await s.Plc("E2", Ready, 2);
        await s.Callback(task, "release", "E1_1"); await s.Cycle();                                 // a late callback of the pick station does not end the drop
        Assert.Equal(0, await s.Register("E2", Left));
        await s.Callback(task, "release", "AREA10"); await s.Cycle(); await s.Plc("E2", Done, 2);
        Assert.Equal(OrderState.Completed, (await s.Order())!.State);
    }

    // ------------------------------------------------------------------ CR-092: a process fixed to an AMR
    [Fact]
    public async Task A_process_fixed_to_an_AMR_sends_its_code_without_a_WCS_AGV_even_when_that_one_is_off()
    {
        await using var s = await SiteAsync(common: true);
        await Assert.ThrowsAsync<WCS.Application.Common.AppException>(() => s.With(sp => sp.GetRequiredService<RcsPlanService>().SaveAsync(Admin, "T-REAL", true, Inherits(RealPlcModes.Live) with { AgvCode = "123456" })));
        var common = await s.With(sp => sp.GetRequiredService<RcsPlanService>().SaveAsync(Admin, "*", false, Common() with { AgvCode = "999" }));
        Assert.Null(common.Plan.AgvCode);                                                        // per process only
        await s.With(sp => sp.GetRequiredService<RcsPlanService>().SaveAsync(Admin, "T-REAL", true, Inherits(RealPlcModes.Live) with { AgvCode = " 1234 " }));
        await s.H.Db(async db => await db.Database.ExecuteSqlRawAsync("UPDATE agvs SET \"Enabled\" = FALSE"));   // no AGV of WCS is needed

        var (order, task) = await RequestedAsync(s, receive: false);
        Assert.Equal("1234", s.Rcs.Bodies("genAgvSchedulingTask").Single().RootElement.GetProperty("agvCode").GetString());
        Assert.Null(order.Legs.Single().AgvId);
        Assert.True((await s.With(sp => sp.GetRequiredService<WCS.Application.Fleet.DispatchModeGuard>().CheckAsync("Legacy"))).Allowed);   // a restart is not refused

        await s.Callback(task, "applyToAgv", "E1_1"); await s.Plc("E1", Ready, 1);
        await s.Callback(task, "release", "E1_1"); await s.Cycle(); await s.Plc("E1", Done, 2);
        await s.Callback(task, "applyFromAgv", "P1_1"); await s.Callback(task, "release", "P1_1"); await s.Cycle();
        Assert.Equal(OrderState.Completed, (await s.Order())!.State);
    }

    // ------------------------------------------------------------------ CR-089: in the Real mode only locations without a PLC have controlled stock
    private static Task<int> RacksAt(Site s, string code) => s.H.Db(async db => await db.Racks.CountAsync(r => r.CurrentLocationId == db.Locations.First(l => l.Code == code).Id));

    [Fact]
    public async Task A_station_that_asks_is_served_without_a_recorded_rack_and_an_occupied_receiving_station_is_still_chosen()
    {
        await using var s = await SiteAsync(atE1: 0);
        await s.H.StockAsync("E2", RackKind.Full, 1);                                              // an old record at the receiving station
        var (order, task) = await RequestedAsync(s);
        Assert.Equal(("E1", "E2"), (order.Legs.Single().SourceLocationCode, order.Legs.Single().DestinationLocationCode));
        Assert.Equal(1, await RacksAt(s, "E1"));                                                   // recorded when the leg was made, with its reason
        await s.Callback(task, "applyToAgv", "E1_1"); await s.Plc("E1", Ready, 1);
        await s.Callback(task, "release", "E1_1"); await s.Cycle(); await s.Plc("E1", Done, 2);
        await s.Callback(task, "applyFromAgv", "E2_1"); await s.Cycle(); await s.Plc("E2", Ready, 2);
        await s.Callback(task, "release", "E2_1"); await s.Cycle(); await s.Plc("E2", Done, 2);
        Assert.Equal(OrderState.Completed, (await s.Order())!.State);
        Assert.Equal((0, 2), (await RacksAt(s, "E1"), await RacksAt(s, "E2")));
    }

    [Fact]
    public async Task A_buffer_stays_controlled_a_full_one_takes_no_rack()
    {
        await using var s = await SiteAsync(atE1: 0);
        await s.H.StockAsync("P1", RackKind.Full, 1);                                              // the only buffer is full and E2 did not ask
        await s.Plc("E1", Request, 1); await s.Kit.TickAsync();
        var order = (await s.Order())!;
        Assert.Equal(OrderState.Waiting, order.State);
        Assert.Empty(order.Legs);
        Assert.Equal(0, await RacksAt(s, "E1"));                                                   // nothing is recorded while the order waits
        Assert.Equal(0, s.Rcs.Count("genAgvSchedulingTask"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_delivery_takes_a_rack_only_from_a_buffer_that_records_one_never_from_a_station_that_did_not_ask(bool bufferStocked)
    {
        await using var s = await SiteAsync(atE1: 1);                                              // a record at the station E1, which did not ask for anything
        var (_, version) = await s.Kit.CreateProcessAsync("T-DEL", RequestType.DeliveryRequest, RackKind.Full, ["E2"],
            new("s1", [Move("s1", 1, "Delivery", "Candidates", "Request", "done", [Src(1, "E1"), Src(2, "P1")]), Done()]));
        await s.Kit.PublishAsync(version);
        await s.With(sp => sp.GetRequiredService<RcsPlanService>().SaveAsync(Admin, "T-DEL", true, Plan(RealPlcModes.Live)));
        if (bufferStocked) await s.H.StockAsync("P1", RackKind.Full, 1);
        await s.Plc("E2", Request, 2); await s.Kit.TickAsync();
        var order = (await s.Order())!;
        if (!bufferStocked) { Assert.Equal(OrderState.Waiting, order.State); Assert.Empty(order.Legs); return; }
        Assert.Equal(("P1", "E2"), (order.Legs.Single().SourceLocationCode, order.Legs.Single().DestinationLocationCode));
    }

    [Fact]
    public async Task A_value_that_was_there_before_the_step_began_is_not_accepted()
    {
        await using var s = await SiteAsync();
        var (_, task) = await RequestedAsync(s);
        await s.Plc("E1", Ready, 1);                                                              // left over / too early
        s.H.Clock.Advance(TimeSpan.FromSeconds(5));
        await s.Callback(task, "applyToAgv", "E1_1"); await s.Cycle(); await s.Cycle();
        Assert.Equal(0, s.Rcs.Count("continueTask"));
        await s.Plc("E1", Ready, 0);
        await s.Plc("E1", Ready, 1);                                                              // a new permission
        Assert.Equal(1, s.Rcs.Count("continueTask"));
    }

    [Fact]
    public async Task Without_a_receive_request_the_rack_goes_to_the_buffer_which_needs_no_PLC()
    {
        await using var s = await SiteAsync();
        var (order, task) = await RequestedAsync(s, receive: false);
        Assert.Equal("P1", order.Legs.Single().DestinationLocationCode);
        await s.Callback(task, "applyToAgv", "E1_1"); await s.Plc("E1", Ready, 1);
        await s.Callback(task, "release", "E1_1"); await s.Cycle(); await s.Plc("E1", Done, 2);
        await s.Callback(task, "applyFromAgv", "P1_1");                                            // free in the WCS inventory: go on at once
        Assert.Equal(2, s.Rcs.Count("continueTask"));
        await s.Callback(task, "release", "P1_1");
        Assert.Equal(OrderState.Completed, (await s.Order())!.State);
        Assert.DoesNotContain(await s.Writes(), w => w.Station == "P1");
        var fed = await s.Register("E1", Feedback); var o = (await s.Order())!;
        Assert.Contains(await s.Writes(), w => w.Station == "E1" && w.Signal == Feedback && w.Value == 2);                       // robot 77 is AMR 2
        Assert.True(fed == 0, $"feedback {fed}; robot {o.Legs.Single().RobotCode}; writes {string.Join(" ", (await s.Writes()).Select(w => $"{w.Station}/{w.Signal}={w.Value}:{w.State}:{w.Detail}"))}");   // robot 77 is AMR 2
    }

    [Fact]
    public async Task A_callback_that_comes_before_its_step_waits_and_is_applied_later()
    {
        await using var s = await SiteAsync();
        var (_, task) = await RequestedAsync(s);
        await s.Callback(task, "applyToAgv", "E1_1");
        Assert.Equal(RcsCallbackStatus.Deferred, (await s.Callback(task, "release", "E1_1")).Status);   // the AMR cannot have left: nothing was released
        await s.Plc("E1", Ready, 1);
        for (var i = 0; i < 3; i++) { s.H.Clock.Advance(TimeSpan.FromSeconds(10)); await s.H.TickAsync(); }
        await s.Cycle();
        Assert.Equal(3, await s.Register("E1", Left));
    }

    [Fact]
    public async Task Shadow_reads_the_PLC_but_writes_nothing_and_sends_no_continueTask()
    {
        await using var s = await SiteAsync(RealPlcModes.Shadow);
        var (_, task) = await RequestedAsync(s);
        await s.Callback(task, "applyToAgv", "E1_1"); await s.Cycle();
        await s.Plc("E1", Ready, 1);
        Assert.Equal(0, s.Rcs.Count("continueTask"));
        var writes = await s.Writes();
        Assert.Contains(writes, w => w.Signal == Ask && w.Value == 1);
        Assert.All(writes, w => Assert.Equal(PlcWriteState.Shadow, w.State));
        Assert.Equal(0, await s.Register("E1", Ask));
    }

    [Fact]
    public async Task A_PLC_error_stops_the_step_and_an_Admin_lets_it_wait_again()
    {
        await using var s = await SiteAsync();
        var (order, task) = await RequestedAsync(s);
        await s.Callback(task, "applyToAgv", "E1_1"); await s.Plc("E1", Ready, 10);
        var leg = order.Legs.Single().Id;
        Assert.Equal("Failed", (await s.With(sp => sp.GetRequiredService<RcsPlanHandshake>().ViewAsync(leg)))!.Phases[0].Stage);
        Assert.Equal(0, s.Rcs.Count("continueTask"));
        s.H.Clock.Advance(TimeSpan.FromSeconds(5));
        await s.With(sp => sp.GetRequiredService<RcsPlanHandshake>().ManualAsync(Admin, leg, LegPhase.Pick, "retry", "station checked"));
        await s.Plc("E1", Ready, 1);
        Assert.Equal(1, s.Rcs.Count("continueTask"));
    }

    [Fact]
    public async Task With_the_physical_PLC_off_a_planned_process_is_not_started_by_it()
    {
        await using var s = await SiteAsync(RealPlcModes.Off);
        await s.Plc("E1", Request, 1);
        Assert.Null(await s.Order());
        Assert.Empty(await s.Writes());
    }

    // ================================================================================ CR-107: as the test app
    private Task<LegPlanView?> View(Site s, Guid leg) => s.With(sp => sp.GetRequiredService<RcsPlanHandshake>().ViewAsync(leg));
    private Task<LegPlanView> Act(Site s, Guid leg, LegPhase phase, string action) => s.With(sp => sp.GetRequiredService<RcsPlanHandshake>().ManualAsync(Admin, leg, phase, action, "checked on site"));
    private static Task<bool> HasEvent(Site s, string kind) => s.H.Db(db => db.RoutingEvents.AnyAsync(x => x.Kind == kind));

    [Fact]
    public async Task CR107_PLC_failure_before_the_AMR_is_let_in_cancels_the_RCS_task_and_clears_the_station()
    {
        await using var s = await SiteAsync();
        var (order, task) = await RequestedAsync(s);
        await s.Callback(task, "applyToAgv", "E1_1"); await s.Cycle();
        Assert.Equal(1, await s.Register("E1", Ask));
        await s.Plc("E1", Done, 1);
        Assert.Equal(1, s.Rcs.Count("cancelTask"));
        Assert.Equal(0, s.Rcs.Count("continueTask"));
        Assert.Equal(OrderState.Cancelled, (await s.Order())!.State);                              // nothing was picked
        Assert.Equal(0, await s.Register("E1", Ask)); Assert.Equal(0, await s.Register("E1", Feedback));
        Assert.True(await HasEvent(s, "RCS_PLAN_ABORTED"));
    }

    private static readonly ActorInfo Operator = new(Guid.NewGuid(), "op1", UserRole.Operator);
    private static async Task<StationBoardRow> Tile(Site s, string station) => (await s.With(sp => sp.GetRequiredService<RcsPlanHandshake>().StationBoardAsync())).Single(x => x.Station == station);
    private static Task<StationBoardRow?> Clear(Site s, string station) => s.With(sp => sp.GetRequiredService<RcsPlanHandshake>().ClearStationAsync(Operator, station, "handled at the station"));

    [Fact]
    public async Task CR127_an_Operator_resets_a_latched_station_with_the_one_button_of_the_station_board()
    {
        await using var s = await SiteAsync();
        Assert.Equal(("Idle", (string?)null), ((await Tile(s, "E1")).State, (await Tile(s, "E1")).Action));
        var (order, task) = await RequestedAsync(s);
        await s.Callback(task, "applyToAgv", "E1_1"); await s.Cycle();
        s.H.Clock.Advance(TimeSpan.FromSeconds(1)); await s.Plc("E1", Ready, 10);
        var tile = await Tile(s, "E1");
        Assert.Equal(("Fault", "reset", order.Id, 10), (tile.State, tile.Action, tile.OrderId!.Value, tile.Feedback!.Value));
        Assert.Equal(10, tile.Ready);
        // an Operator may end a step, but not do the other manual actions
        await Assert.ThrowsAsync<WCS.Application.Common.AppException>(() => s.With(sp => sp.GetRequiredService<RcsPlanHandshake>().ManualAsync(Operator, order.Legs.Single().Id, LegPhase.Pick, "retry", "x")));
        await Clear(s, "E1"); await s.Cycle();
        Assert.Equal(1, s.Rcs.Count("cancelTask"));
        Assert.Equal(0, await s.Register("E1", Feedback));
        Assert.Null((await Tile(s, "E1")).Action);                                                         // nothing left to clear
        Assert.Equal("STATION_NOTHING_TO_CLEAR", (await Assert.ThrowsAsync<WCS.Application.Common.AppException>(() => Clear(s, "E1"))).Code);
    }

    [Fact]
    public async Task CR127_the_button_cancels_a_step_the_AMR_has_not_entered_and_cancels_the_order_with_the_RCS_when_it_has()
    {
        await using var s = await SiteAsync();
        var (order, task) = await RequestedAsync(s);
        Assert.Equal(("Running", "cancel"), ((await Tile(s, "E1")).State, (await Tile(s, "E1")).Action));
        await s.Callback(task, "applyToAgv", "E1_1"); await s.Cycle(); await s.Plc("E1", Ready, 1);
        Assert.Equal(1, s.Rcs.Count("continueTask"));                                                    // the AMR is let into E1
        Assert.Equal("cancelOrder", (await Tile(s, "E1")).Action);
        await Clear(s, "E1");
        Assert.Equal(1, s.Rcs.Count("cancelTask"));
        Assert.Equal(OrderState.ReconciliationRequired, (await s.Order())!.State);                      // CR-124: a person checks where the rack is
    }

    [Fact]
    public async Task CR127_an_Operator_cancels_a_step_before_the_AMR_arrives()
    {
        await using var s = await SiteAsync();
        await RequestedAsync(s);
        await Clear(s, "E1");
        Assert.Equal(1, s.Rcs.Count("cancelTask"));
        Assert.Equal(OrderState.Cancelled, (await s.Order())!.State);
    }

    [Fact]
    public async Task CR107_PLC_error_10_latches_the_station_until_an_Admin_resets_it()
    {
        await using var s = await SiteAsync();
        var (order, task) = await RequestedAsync(s);
        var leg = order.Legs.Single().Id;
        await s.Callback(task, "applyToAgv", "E1_1"); await s.Plc("E1", Ready, 10);
        Assert.Equal(0, await s.Register("E1", Ask)); Assert.Equal(10, await s.Register("E1", Feedback));
        Assert.Equal(0, s.Rcs.Count("continueTask"));
        var att = await s.With(sp => sp.GetRequiredService<RcsPlanHandshake>().AttentionAsync());
        Assert.Contains(att, a => a.Kind == "Fault" && a.Station == "E1" && !a.Safety);
        await Act(s, leg, LegPhase.Pick, "reset"); await s.Cycle();
        Assert.Equal(1, s.Rcs.Count("cancelTask"));
        Assert.Equal(0, await s.Register("E1", Feedback));
        Assert.True((await s.Order())!.IsTerminal || (await s.Order())!.State == OrderState.ReconciliationRequired);
    }

    [Fact]
    public async Task CR107_PLC_failure_while_the_AMR_is_in_the_station_latches_with_a_safety_warning()
    {
        await using var s = await SiteAsync();
        var (_, task) = await RequestedAsync(s);
        await s.Callback(task, "applyToAgv", "E1_1"); await s.Plc("E1", Ready, 1);
        Assert.Equal(1, s.Rcs.Count("continueTask"));
        await s.Plc("E1", Done, 1);
        Assert.Equal(0, await s.Register("E1", Ask)); Assert.Equal(10, await s.Register("E1", Feedback));
        Assert.Equal(0, s.Rcs.Count("cancelTask"));                                               // the AMR is inside: nothing is cancelled by itself
        Assert.True(await HasEvent(s, "PLC_SAFETY_FAULT"));
        Assert.Contains(await s.With(sp => sp.GetRequiredService<RcsPlanHandshake>().AttentionAsync()), a => a.Safety);
    }

    [Fact]
    public async Task CR107_failed_PLC_evaluation_after_the_AMR_left_clears_to_0_0_and_asks_for_reconciliation()
    {
        await using var s = await SiteAsync();
        var (_, task) = await RequestedAsync(s);
        await s.Callback(task, "applyToAgv", "E1_1"); await s.Plc("E1", Ready, 1);
        await s.Callback(task, "release", "E1_1"); await s.Cycle();
        Assert.Equal(3, await s.Register("E1", Left));
        await s.Plc("E1", Done, 1);
        Assert.Equal(0, await s.Register("E1", Ask)); Assert.Equal(0, await s.Register("E1", Feedback));   // never 10
        Assert.Equal(OrderState.ReconciliationRequired, (await s.Order())!.State);
        Assert.Null((await s.Order())!.Legs.Single().PickConfirmedAt);
    }

    [Fact]
    public async Task CR107_a_request_lost_before_the_AMR_is_let_in_pauses_the_step_until_the_operator_continues()
    {
        await using var s = await SiteAsync();
        var (order, task) = await RequestedAsync(s);
        var leg = order.Legs.Single().Id;
        await s.Plc("E1", Request, 0);
        Assert.Equal("Paused", (await View(s, leg))!.Phases[0].Stage);
        await s.Callback(task, "applyToAgv", "E1_1"); await s.Cycle();
        await s.Plc("E1", Ready, 1);
        Assert.Equal(0, s.Rcs.Count("continueTask"));                                             // not let in while paused
        Assert.Contains(await s.With(sp => sp.GetRequiredService<RcsPlanHandshake>().AttentionAsync()), a => a.Kind == "RequestLost");
        await Act(s, leg, LegPhase.Pick, "continue"); await s.Cycle();
        Assert.Equal(1, s.Rcs.Count("continueTask"));
    }

    [Fact]
    public async Task CR107_a_request_lost_can_be_cancelled_by_the_operator()
    {
        await using var s = await SiteAsync();
        var (order, _) = await RequestedAsync(s);
        await s.Plc("E1", Request, 0);
        await Act(s, order.Legs.Single().Id, LegPhase.Pick, "cancel");
        Assert.Equal(1, s.Rcs.Count("cancelTask"));
        Assert.Equal(OrderState.Cancelled, (await s.Order())!.State);
    }

    private static Task<OrderDto> CancelOrder(Site s, Guid order) => s.With(sp => sp.GetRequiredService<RcsPlanHandshake>().CancelOrderAsync(order, "not needed", "root"));

    [Fact]
    public async Task CR124_cancel_before_the_AMR_is_let_in_sends_cancelTask_first_and_cancels_the_order_when_the_RCS_accepts()
    {
        await using var s = await SiteAsync();
        var (order, task) = await RequestedAsync(s);
        await s.Callback(task, "applyToAgv", "E1_1"); await s.Cycle();
        Assert.Equal(1, await s.Register("E1", Ask));                                               // the station was told the AMR arrived
        var dto = await CancelOrder(s, order.Id);
        Assert.Equal(1, s.Rcs.Count("cancelTask"));
        Assert.Equal("Cancelled", dto.State);
        Assert.Equal("5", s.Rcs.TaskOf(s.Rcs.Bodies("cancelTask")[0].RootElement.GetProperty("taskCode").GetString()!)!.Status);
        await s.Cycle(); await s.Cycle();
        Assert.Equal((0, 0), (await s.Register("E1", Ask), await s.Register("E1", Feedback)));    // CR-107: AGV_ / Mission_Feedback = 0
        Assert.Equal(0, await s.H.Db(db => db.Reservations.CountAsync(r => r.Status == ReservationStatus.Active)));
        Assert.NotNull(await s.Kit.RackAtAsync("E1"));                                               // no rack moved, no inventory change
    }

    [Fact]
    public async Task CR124_when_the_RCS_refuses_the_cancel_the_order_is_not_cancelled_in_WCS()
    {
        await using var s = await SiteAsync();
        var (order, _) = await RequestedAsync(s);
        s.Rcs.ForceNextCode = "1";
        var refused = await Assert.ThrowsAsync<WCS.Application.Common.AppException>(() => CancelOrder(s, order.Id));
        Assert.Equal("RCS_CANCEL_NOT_ACCEPTED", refused.Code);
        var kept = (await s.Order())!;
        Assert.False(kept.IsTerminal); Assert.NotEqual(OrderState.ReconciliationRequired, kept.State);
        Assert.True(await HasEvent(s, "ORDER_CANCEL_REFUSED"));
        Assert.Equal("Cancelled", (await CancelOrder(s, order.Id)).State);                          // the operator tries again: accepted
        Assert.Equal(2, s.Rcs.Count("cancelTask"));
    }

    [Fact]
    public async Task CR130_a_forced_cancel_cancels_the_order_in_WCS_although_the_RCS_refuses()
    {
        await using var s = await SiteAsync();
        var (order, task) = await RequestedAsync(s);
        await s.Callback(task, "applyToAgv", "E1_1"); await s.Cycle();
        Assert.Equal(1, await s.Register("E1", Ask));
        s.Rcs.ForceNextCode = "1";                                                                   // the RCS refuses the cancel
        var dto = await s.With(sp => sp.GetRequiredService<RcsPlanHandshake>().CancelOrderAsync(order.Id, "checked on the RCS", "root", default, force: true));
        Assert.Equal("Cancelled", dto.State);
        Assert.Equal(1, s.Rcs.Count("cancelTask"));                                                  // the RCS was asked first
        Assert.True(await HasEvent(s, "ORDER_CANCEL_FORCED"));
        Assert.False(await HasEvent(s, "ORDER_CANCEL_REFUSED"));
        await s.Cycle(); await s.Cycle();
        Assert.Equal((0, 0), (await s.Register("E1", Ask), await s.Register("E1", Feedback)));     // the station is told 0 / 0
        Assert.Equal(0, await s.H.Db(db => db.Reservations.CountAsync(r => r.Status == ReservationStatus.Active)));
        Assert.NotNull(await s.Kit.RackAtAsync("E1"));                                                // no inventory change
    }

    [Fact]
    public async Task CR124_cancel_after_the_AMR_was_let_in_sends_cancelTask_and_the_order_needs_reconciliation()
    {
        await using var s = await SiteAsync();
        var (order, task) = await RequestedAsync(s);
        await s.Callback(task, "applyToAgv", "E1_1"); await s.Cycle(); await s.Plc("E1", Ready, 1);
        Assert.Equal(1, s.Rcs.Count("continueTask"));                                                // the AMR is let into E1
        var dto = await CancelOrder(s, order.Id);
        Assert.Equal(1, s.Rcs.Count("cancelTask"));
        Assert.Equal("ReconciliationRequired", dto.State);
        await s.Cycle(); await s.Cycle();
        Assert.Equal(0, await s.Register("E1", Ask));
        Assert.NotNull(await s.Kit.RackAtAsync("E1"));                                               // inventory unchanged: a person checks
    }

    [Fact]
    public async Task CR107_without_the_last_left_callback_the_RCS_task_status_9_counts_as_the_AMR_having_left()
    {
        await using var s = await SiteAsync();
        var (_, task) = await RequestedAsync(s);
        await s.Callback(task, "applyToAgv", "E1_1"); await s.Plc("E1", Ready, 1);
        await s.Callback(task, "release", "E1_1"); await s.Cycle(); await s.Plc("E1", Done, 2);
        await s.Callback(task, "ApplyFromAgv", "E2_1"); await s.Cycle(); await s.Plc("E2", Ready, 2);
        Assert.Equal(2, s.Rcs.Count("continueTask"));
        await s.Cycle();
        Assert.NotEqual(6, await s.Register("E2", Left));                                         // not yet: the RCS still runs the task
        s.Rcs.TaskOf(task)!.Status = "9";
        s.H.Clock.Advance(TimeSpan.FromSeconds(6)); await s.Cycle(); await s.Cycle();
        Assert.Equal(6, await s.Register("E2", Left));
        Assert.True(await HasEvent(s, "RCS_PLAN_LEFT_BY_STATUS"));
        await s.Plc("E2", Done, 2);
        Assert.Equal(OrderState.Completed, (await s.Order())!.State);
    }

    [Fact]
    public async Task CR107_a_step_waiting_too_long_gives_one_warning()
    {
        await using var s = await SiteAsync();
        var (order, task) = await RequestedAsync(s);
        await s.Callback(task, "applyToAgv", "E1_1"); await s.Cycle();
        s.H.Clock.Advance(TimeSpan.FromSeconds(11)); await s.Cycle(); await s.Cycle();
        var view = (await View(s, order.Legs.Single().Id))!.Phases[0];
        Assert.True(view.Overdue);
        Assert.Equal(1, await s.H.Db(db => db.RoutingEvents.CountAsync(x => x.Kind == "WAIT_TIMEOUT_WARNING")));
        Assert.Contains(await s.With(sp => sp.GetRequiredService<RcsPlanHandshake>().AttentionAsync()), a => a.Kind == "Overdue");
        Assert.Equal(0, s.Rcs.Count("cancelTask"));                                               // a warning only
    }

    [Fact]
    public async Task CR163_an_AMR_that_does_not_leave_after_continueTask_gives_a_warning_then_an_error_and_nothing_is_sent_or_changed()
    {
        await using var s = await SiteAsync();
        var (order, task) = await RequestedAsync(s);
        await s.Callback(task, "applyToAgv", "E1_1"); await s.Plc("E1", Ready, 1);
        Assert.Equal(1, s.Rcs.Count("continueTask"));
        await s.Cycle();
        Assert.Equal(0, await s.H.Db(db => db.RoutingEvents.CountAsync(x => x.Kind.StartsWith("WAIT_AFTER_CONTINUE"))));       // too early
        s.H.Clock.Advance(TimeSpan.FromSeconds(181)); await s.Cycle(); await s.Cycle();
        Assert.Equal(1, await s.H.Db(db => db.RoutingEvents.CountAsync(x => x.Kind == "WAIT_AFTER_CONTINUE_WARNING")));        // once
        Assert.Equal(0, await s.H.Db(db => db.RoutingEvents.CountAsync(x => x.Kind == "WAIT_AFTER_CONTINUE_CRITICAL")));
        s.H.Clock.Advance(TimeSpan.FromSeconds(500)); await s.Cycle(); await s.Cycle();
        Assert.Equal(1, await s.H.Db(db => db.RoutingEvents.CountAsync(x => x.Kind == "WAIT_AFTER_CONTINUE_CRITICAL")));
        Assert.Equal(1, await s.H.Db(db => db.RoutingEvents.CountAsync(x => x.Kind == "WAIT_AFTER_CONTINUE_WARNING")));
        var detail = await s.H.Db(db => db.RoutingEvents.Where(x => x.Kind == "WAIT_AFTER_CONTINUE_CRITICAL").Select(x => x.Detail).SingleAsync());
        Assert.Contains("PLC E1", detail);                                                                                    // the station signals are in the entry
        Assert.Equal(1, s.Rcs.Count("continueTask"));                                                                         // nothing was sent again
        Assert.Equal(0, s.Rcs.Count("cancelTask"));
        Assert.NotEqual(OrderState.Cancelled, (await s.Order())!.State);                                                      // the order is not touched
    }

    [Fact]
    public void CR163_the_runtime_memory_logs_a_changed_status_at_once_and_an_unchanged_one_only_after_the_repeat_time()
    {
        var m = new PlanRuntimeMemory(); var t0 = DateTimeOffset.UnixEpoch; var repeat = TimeSpan.FromSeconds(300);
        Assert.True(m.Observe("k", "2|22444", t0, repeat));
        Assert.False(m.Observe("k", "2|22444", t0.AddSeconds(30), repeat));
        Assert.True(m.Observe("k", "9|22444", t0.AddSeconds(31), repeat));       // changed
        Assert.True(m.Observe("k", "9|22444", t0.AddSeconds(400), repeat));      // repeated after the repeat time
        Assert.True(m.Probe("p", t0, TimeSpan.FromSeconds(30)));
        Assert.False(m.Probe("p", t0.AddSeconds(10), TimeSpan.FromSeconds(30)));
        Assert.True(m.Probe("p", t0.AddSeconds(31), TimeSpan.FromSeconds(30)));
    }

    [Fact]
    public async Task CR107_manual_trigger_mode_waits_for_the_operator_to_create_the_task_and_to_let_the_AMR_in()
    {
        await using var s = await SiteAsync(common: true);
        await s.With(sp => sp.GetRequiredService<RcsPlanService>().SaveAsync(Admin, "*", false, Common() with { ManualTrigger = true }));
        await s.Plc("E2", Request, 2); await s.Plc("E1", Request, 1); await s.Kit.TickAsync();
        Assert.Null(await s.Order());
        Assert.Equal(0, s.Rcs.Count("genAgvSchedulingTask"));
        var pending = await s.With(sp => sp.GetRequiredService<RcsPlanService>().PendingRequestsAsync());
        Assert.Equal(["E1", "E2"], pending.Where(p => p.State == "Manual").Select(p => p.Station).Order());
        foreach (var station in new[] { "E2", "E1" }) { await s.With<int>(async sp => { await sp.GetRequiredService<RcsPlanService>().AcceptRequestAgainAsync(Admin, station); return 0; }); await s.Cycle(); }
        await s.Kit.TickAsync();
        var order = (await s.Order())!;
        var task = order.Legs.Single().AgvRequestCode;
        Assert.Equal(1, s.Rcs.Count("genAgvSchedulingTask"));
        await s.Callback(task, "applyToAgv", "E1_1"); await s.Plc("E1", Ready, 1);
        Assert.Equal("AwaitManualTrigger", (await View(s, order.Legs.Single().Id))!.Phases[0].Stage);
        Assert.Equal(0, s.Rcs.Count("continueTask"));
        await Act(s, order.Legs.Single().Id, LegPhase.Pick, "trigger");
        Assert.Equal(1, s.Rcs.Count("continueTask"));
    }

    // ================================================================================ CR-108: a task only while both stations still ask
    [Fact]
    public async Task CR108_a_waiting_order_is_cancelled_when_its_station_withdraws_the_request()
    {
        await using var s = await SiteAsync();
        await s.H.StockAsync("P1", RackKind.Full, 1);                                              // no destination: the order waits
        await s.Plc("E1", Request, 1); await s.Kit.TickAsync();
        Assert.Equal(OrderState.Waiting, (await s.Order())!.State);
        await s.Plc("E1", Request, 0);
        Assert.Equal(OrderState.Waiting, (await s.Order())!.State);                                 // a moment at 0 is a bounce (CR-101)
        s.H.Clock.Advance(TimeSpan.FromSeconds(6)); await s.Cycle();
        Assert.Equal(OrderState.Cancelled, (await s.Order())!.State);
        s.H.Clock.Advance(TimeSpan.FromSeconds(6));
        await s.Plc("E2", Request, 2); await s.Kit.TickAsync();
        Assert.Equal(0, s.Rcs.Count("genAgvSchedulingTask"));                                  // the withdrawn request never runs
        Assert.DoesNotContain(await s.Writes(), w => w.Signal != Feedback);                       // no AGV_ value: nothing moved
    }

    [Fact]
    public async Task CR108_a_withdrawn_receive_request_brings_no_rack()
    {
        await using var s = await SiteAsync();
        await s.H.StockAsync("P1", RackKind.Full, 1);
        await s.Plc("E2", Request, 2); await s.Plc("E2", Request, 0);
        s.H.Clock.Advance(TimeSpan.FromSeconds(6)); await s.Cycle();
        await s.Plc("E1", Request, 1); await s.Kit.TickAsync();
        Assert.Equal(OrderState.Waiting, (await s.Order())!.State);
        Assert.Equal(0, s.Rcs.Count("genAgvSchedulingTask"));
    }

    [Fact]
    public async Task CR108_a_waiting_order_goes_as_soon_as_the_receiving_station_asks()
    {
        await using var s = await SiteAsync();
        await s.H.StockAsync("P1", RackKind.Full, 1);
        await s.Plc("E1", Request, 1); await s.Kit.TickAsync();
        Assert.Equal(0, s.Rcs.Count("genAgvSchedulingTask"));
        s.H.Clock.Advance(TimeSpan.FromSeconds(6)); await s.Cycle();                                // E1 still asks: the order keeps waiting
        Assert.Equal(OrderState.Waiting, (await s.Order())!.State);
        await s.Plc("E2", Request, 2); await s.Kit.TickAsync();
        Assert.Equal(1, s.Rcs.Count("genAgvSchedulingTask"));
        Assert.Equal("E2", (await s.Order())!.Legs.Single().DestinationLocationCode);
    }

    [Fact]
    public async Task CR108_once_the_task_is_sent_a_withdrawal_follows_the_CR107_pause()
    {
        await using var s = await SiteAsync();
        var (order, _) = await RequestedAsync(s);
        await s.Plc("E1", Request, 0);
        Assert.NotEqual(OrderState.Cancelled, (await s.Order())!.State);
        Assert.Equal("Paused", (await View(s, order.Legs.Single().Id))!.Phases[0].Stage);
    }

    // ================================================================================ CR-145: the CNC / QC label is display only
    private static Task SetRole(Site s, string code, StationRole? role) => s.With(sp => sp.GetRequiredService<WCS.Application.Config.OperationalConfigService>().SetStationDisplayRoleAsync(code, role));

    [Fact]
    public async Task CR145_the_station_board_carries_the_declared_role_and_nothing_else_of_the_location_changes()
    {
        await using var s = await SiteAsync();
        Assert.Null((await Tile(s, "E1")).StationRole);
        var before = await s.H.Db(db => db.Locations.AsNoTracking().SingleAsync(x => x.Code == "E1"));

        await SetRole(s, "E1", StationRole.CncStation); await SetRole(s, "E2", StationRole.AutoQcStation);

        Assert.Equal("CncStation", (await Tile(s, "E1")).StationRole);
        Assert.Equal("AutoQcStation", (await Tile(s, "E2")).StationRole);
        var after = await s.H.Db(db => db.Locations.AsNoTracking().SingleAsync(x => x.Code == "E1"));
        Assert.Equal((before.RackCapacity, before.AllowedRackKind, before.Enabled, before.RequiresPlcPermission, before.ProductModelId, before.LastInventoryChangeAt),
            (after.RackCapacity, after.AllowedRackKind, after.Enabled, after.RequiresPlcPermission, after.ProductModelId, after.LastInventoryChangeAt));   // no inventory mark, no model, no capacity
        await SetRole(s, "E1", null);
        Assert.Null((await Tile(s, "E1")).StationRole);
    }

    [Fact]
    public async Task CR145_only_CNC_and_QC_can_be_declared_and_another_role_is_never_replaced()
    {
        await using var s = await SiteAsync();
        await Assert.ThrowsAsync<DomainException>(() => SetRole(s, "E1", StationRole.BufferPosition));
        await Assert.ThrowsAsync<DomainException>(() => SetRole(s, "E1", StationRole.ManualQcStation));
        await s.H.Db(async db => { (await db.Locations.SingleAsync(x => x.Code == "E2")).SetModelAndRole(null, StationRole.ManualQcStation, s.H.Clock.UtcNow); await db.SaveChangesAsync(); return 0; });
        await Assert.ThrowsAsync<DomainException>(() => SetRole(s, "E2", StationRole.CncStation));
        Assert.Null((await Tile(s, "E2")).StationRole);                                                  // a manual QC station is not shown as CNC / QC
        await Assert.ThrowsAsync<WCS.Application.Common.AppException>(() => SetRole(s, "ZZ9", StationRole.CncStation));
    }

    [Fact]
    public async Task CR145_declaring_the_roles_does_not_change_what_a_request_does()
    {
        async Task<(OrderState, string?, int)> Run(bool withRoles)
        {
            await using var s = await SiteAsync();
            await s.H.StockAsync("P1", RackKind.Full, 1);
            if (withRoles) { await SetRole(s, "E1", StationRole.CncStation); await SetRole(s, "E2", StationRole.AutoQcStation); }
            await s.Plc("E1", Request, 1); await s.Kit.TickAsync();
            await s.Plc("E2", Request, 2); await s.Kit.TickAsync();
            var order = (await s.Order())!;
            return (order.State, order.Legs.SingleOrDefault()?.DestinationLocationCode, s.Rcs.Count("genAgvSchedulingTask"));
        }
        Assert.Equal(await Run(false), await Run(true));
    }
}
