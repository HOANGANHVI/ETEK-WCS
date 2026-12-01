using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using WCS.Application.Abstractions;
using WCS.Application.Auth;
using WCS.Application.Common;
using WCS.Application.Config;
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
/// CR-083 – the E1 → E2 process in Real mode: continueTask is released by the (simulated) PLC. Real PostgreSQL and route engine, a MOCK of the RCS API; callbacks and PLC values are played by the test.
/// It proves the order in which WCS acts; it proves NOTHING about a real RCS, AMR or PLC. Position codes, methods, task type and sequence numbers are TEST data entered as an Admin would.
/// </summary>
[Collection("Database")]
public class Cr083PlcDrivenContinueTests(DatabaseFixture fixture)
{
    private const string Request = "PLC_MissionRequest", Ready = "PLC_ReaddyTranfer", Done = "PLC_MissionCompleted";
    private static readonly ActorInfo Admin = new(Guid.NewGuid(), "root", UserRole.Admin);
    private static readonly RcsPlanDefinition Plan = new("TESTTRIP",
        new("E1", "00", "applyToAgv", "E1_1", "2", "release", "E1_1"),
        new("E2", "00", "applyFromAgv", "E2_1", "4", "release", "E2_1"), SkipReceiveRequest: true);

    private sealed record Site(RoutingKit Kit, MockRcsServer Rcs) : IAsyncDisposable
    {
        public Harness H => Kit.H;
        public Task<T> With<T>(Func<IServiceProvider, Task<T>> f) => Kit.With(f);
        public Task<SignalEntry> Signal(string station, string signal, string value, string? previous = null) =>
            With(async sp => (await sp.GetRequiredService<PlcSignalHandshake>().ReceiveAsync(station, "PLC-T3", station, signal, previous, value))!);
        public int Register(string station) => H.Services.GetRequiredService<PlcHandshakeState>().Register(station);
        public async ValueTask DisposeAsync() { await Kit.DisposeAsync(); await Rcs.DisposeAsync(); }

        private int _callbacks;
        public Task<RcsCallbackResult> Callback(string taskCode, string method, string position, string? reqCode = null) => With(sp => sp.GetRequiredService<RcsCallbackService>()
            .HandleAsync($$"""{"reqCode":"{{reqCode ?? "cb" + (++_callbacks)}}","method":"{{method}}","robotCode":"1","taskCode":"{{taskCode}}","currentPositionCode":"{{position}}"}"""));
        public Task<LegPlanView?> View(Guid legId) => With(sp => sp.GetRequiredService<RcsPlanHandshake>().ViewAsync(legId));
        public void Activate(bool real = true) => With(sp => Task.FromResult(sp.GetRequiredService<PlcSimulationService>().Activate("root", true, real))).GetAwaiter().GetResult();
        public void RealMode() => H.Services.GetRequiredService<IExecutionModeProvider>().Update(new ExecutionModeSnapshot(ExecutionMode.Real, true, false, null, H.Clock.UtcNow, "t"));
    }

    private async Task<Site> SiteAsync(bool savePlan = true, bool activate = true)
    {
        var rcs = await MockRcsServer.StartAsync();
        var kit = await RoutingKit.CreateAsync(fixture);
        var site = new Site(kit, rcs);
        await kit.H.Db(async db =>
        {
            var now = kit.H.Clock.UtcNow;
            foreach (var code in new[] { "E1", "E2" }) db.Locations.Add(new Location(code, code, LocationType.Station, 1, AllowedRackKind.Any, true, now));
            var c = new PlcConnection("PLC-T3", "PLC-T3", "10.0.0.1", now);
            c.Update("PLC-T3", "10.0.0.1", null, null, null, null, null, null, null, null, null, true, "test", now);
            db.PlcConnections.Add(c);
            await db.SaveChangesAsync();
            var n = 20;
            foreach (var code in new[] { "E1", "E2" }) { var st = new PlcStation(code, "PLC-T3", ++n, now); st.Update(code, true, now); db.PlcStations.Add(st); }
            await db.SaveChangesAsync();
            var address = 2000;
            foreach (var code in new[] { "E1", "E2" })
            {
                var p = new StationIoPoint("PLC-T3", code, 1, "Handshake", "Request_Ack", PlcSignalDirection.SoftwareToPlc, PlcDataType.Bool, "M9101", "test", now);
                p.ConfigureAddress($"M{++address}", null, null, now); p.Approve("engineer", now); db.StationIoPoints.Add(p);
            }
            await db.SaveChangesAsync();
            return 0;
        });
        var (_, version) = await kit.CreateProcessAsync("T-E1E2", RequestType.PickupRequest, RackKind.Full, ["E1"], new("s1", [Move("s1", 1, "Pickup", "Request", "Candidates", "done", [Dest(1, "E2")]), Done()]));
        await kit.PublishAsync(version);
        await kit.H.StockAsync("E1", RackKind.Full, 1);
        await site.With<int>(async sp => { await sp.GetRequiredService<ConnectionConfigService>().UpdateRcsAsync(
            new UpdateRcsCommand(true, new RcsSettings("MockRCS", "127.0.0.1", rcs.Port, "http://127.0.0.1", ConnectionOptions.AuthNone, null, 1500), null, false, null, false, "test")); return 0; });
        if (savePlan) await site.With(sp => sp.GetRequiredService<RcsPlanService>().SaveAsync(Admin, "T-E1E2", true, Plan));
        site.RealMode();
        if (activate) site.Activate();
        return site;
    }

    private static async Task<(TransportOrder Order, TransportLeg Leg)> RequestedAsync(Site s)
    {
        var request = await s.Signal("E1", Request, "1");
        Assert.True(request.Result == "Accepted", request.Code + ": " + request.Detail);
        await s.Kit.TickAsync();
        var order = await s.Kit.OrderAsync(request.OrderId!.Value);
        var leg = order.Legs.Single();
        Assert.True(leg.AgvTaskCode is not null, $"{order.State} {order.StateReason} {leg.StateReason}");
        return (order, leg);
    }

    private static string Body(Site s, string api, int i, string field) => s.Rcs.Bodies(api)[i].RootElement.GetProperty(field).ToString();

    [Fact]
    public async Task The_nine_steps_move_the_rack_from_E1_to_E2_with_two_continueTask_released_by_the_PLC()
    {
        await using var s = await SiteAsync();
        var (order, leg) = await RequestedAsync(s);                                                          // 1
        Assert.Equal(ExecutionMode.Real, order.ExecutionMode);
        var create = s.Rcs.Bodies("genAgvSchedulingTask").Single().RootElement;
        Assert.Equal("TESTTRIP", create.GetProperty("taskTyp").GetString());
        Assert.Equal(["E1:00", "E2:00"], create.GetProperty("positionCodePath").EnumerateArray().Select(p => p.GetProperty("positionCode").GetString() + ":" + p.GetProperty("type").GetString()));
        Assert.False(create.TryGetProperty("agvCode", out _));
        var task = leg.AgvRequestCode;

        Assert.Equal("Rejected", (await s.Signal("E1", Ready, "1")).Result == "Accepted" ? "Accepted" : "Rejected");   // before the AMR arrived: nothing is sent
        Assert.Equal(0, s.Rcs.Count("continueTask"));

        Assert.Equal(RcsCallbackStatus.Applied, (await s.Callback(task, "applyToAgv", "E1_1")).Status);       // 2
        Assert.Equal(PlcSignalNames.RequestPick, s.Register("E1"));
        Assert.Equal(RcsCallbackStatus.Ignored, (await s.Callback(task, "applyToAgv", "E1_1")).Status);       // the same step again: nothing
        Assert.Equal("WRONG_VALUE", (await s.Signal("E1", Ready, "2")).Code);
        Assert.Equal(0, s.Rcs.Count("continueTask"));

        var ready = await s.Signal("E1", Ready, "1");                                                         // 3
        Assert.Equal(("Accepted", "STEP_CONFIRMED"), (ready.Result, ready.Code));
        Assert.Equal((task, "2"), (Body(s, "continueTask", 0, "taskCode"), Body(s, "continueTask", 0, "taskSeq")));
        Assert.False(s.Rcs.Bodies("continueTask")[0].RootElement.TryGetProperty("nextPositionCode", out _));
        Assert.Equal("SIGNAL_NOT_EXPECTED", (await s.Signal("E1", Ready, "1")).Code);                          // a held signal sends nothing more
        Assert.Equal("SIGNAL_NOT_EXPECTED", (await s.Signal("E1", Done, "2")).Code);                           // not before the AMR left
        Assert.Null((await s.Kit.OrderAsync(order.Id)).Legs.Single().PickConfirmedAt);

        await s.Callback(task, "release", "E1_1");                                                            // 4
        Assert.Equal(PlcSignalNames.PickDone, s.Register("E1"));
        Assert.Equal("MISSION_COMPLETED", (await s.Signal("E1", Done, "2")).Code);                             // 5
        var picked = (await s.Kit.OrderAsync(order.Id)).Legs.Single();
        Assert.NotNull(picked.PickConfirmedAt); Assert.Null(picked.DropConfirmedAt);
        Assert.Null((await s.Kit.RackAtAsync("E1")));

        await s.Callback(task, "applyFromAgv", "E2_1");                                                       // 6
        Assert.Equal(PlcSignalNames.RequestDrop, s.Register("E2"));
        Assert.Equal("STEP_CONFIRMED", (await s.Signal("E2", Ready, "2")).Code);                               // 7
        Assert.Equal("4", Body(s, "continueTask", 1, "taskSeq"));
        await s.Callback(task, "release", "E2_1");                                                            // 8
        Assert.Equal(PlcSignalNames.DropDone, s.Register("E2"));
        Assert.Equal("MISSION_COMPLETED", (await s.Signal("E2", Done, "2")).Code);                             // 9

        var done = await s.Kit.OrderAsync(order.Id);
        Assert.Equal(OrderState.Completed, done.State);
        Assert.NotNull(await s.Kit.RackAtAsync("E2"));
        for (var i = 0; i < 3; i++) { await s.Kit.TickAsync(); await s.H.TickAsync(); s.H.Clock.Advance(TimeSpan.FromSeconds(20)); }
        Assert.Equal(2, s.Rcs.Count("continueTask")); Assert.Equal(1, s.Rcs.Count("genAgvSchedulingTask"));
        Assert.Equal(0, s.Register("E1")); Assert.Equal(0, s.Register("E2"));
        Assert.All((await s.Kit.TransactionsAsync(order.Id)), t => Assert.Equal(StationTransactionState.Completed, t.State));
        var view = await s.View(done.Legs.Single().Id);
        Assert.Equal(["Completed", "Completed"], view!.Phases.Select(p => p.Stage));
    }

    [Fact]
    public async Task A_destination_needs_no_receive_request_and_a_rack_recorded_on_the_station_does_not_hold_the_order()
    {
        await using var s = await SiteAsync();
        await s.H.StockAsync("E2", RackKind.Full, 1);
        var request = await s.Signal("E1", Request, "1");
        await s.Kit.TickAsync();
        Assert.Equal(OrderState.InProgress, (await s.Kit.OrderAsync(request.OrderId!.Value)).State);   // CR-089: the stock of a PLC station is not controlled in the Real mode
        Assert.Equal(1, s.Rcs.Count("genAgvSchedulingTask"));
    }

    [Fact]
    public async Task Simulated_signals_reach_the_real_RCS_only_with_a_plan_and_the_real_AMR_confirmation()
    {
        await using (var s = await SiteAsync(activate: false))
        {
            Assert.Equal("RCS_PLAN_NEEDS_PLC_SIMULATION", (await Assert.ThrowsAsync<AppException>(() => s.Kit.StartAsync("button", "E1", RequestType.PickupRequest, RackKind.Full, "T-E1E2"))).Code);
            s.Activate(real: false);
            Assert.Equal("SIMULATION_NOT_CONFIRMED_FOR_REAL", (await s.Signal("E1", Request, "1")).Code);
            s.Activate();
            var started = await s.Kit.StartAsync("button", "E1", RequestType.PickupRequest, RackKind.Full, "T-E1E2");   // the button of the multi-leg page
            await s.Kit.TickAsync();
            Assert.Equal(1, s.Rcs.Count("genAgvSchedulingTask"));
            var leg = (await s.Kit.OrderAsync(started.Order.Id)).Legs.Single();
            await s.Callback(leg.AgvRequestCode, "applyToAgv", "E1_1");
            s.Activate(real: false);                                                                          // the confirmation is withdrawn while an order runs
            Assert.Equal("SIMULATION_NOT_CONFIRMED_FOR_REAL", (await s.Signal("E1", Ready, "1")).Code);
            Assert.Equal(0, s.Rcs.Count("continueTask"));
            Assert.Equal("SIMULATION_PLAN_ORDER_RUNNING", (await Assert.ThrowsAsync<AppException>(() => s.With(async sp => await sp.GetRequiredService<PlcSimulationService>().DeactivateAsync()))).Code);
        }
        await using var other = await SiteAsync(savePlan: false);
        Assert.Equal(SimulationCodes.RealMode, (await other.Signal("E1", Request, "1")).Code);               // a process without a plan: unchanged (CR-041)
        Assert.Equal(0, other.Rcs.Count("genAgvSchedulingTask"));
    }

    [Theory]
    [InlineData(RackKind.Full)]
    [InlineData(RackKind.Empty)]
    public async Task A_simulated_request_picks_the_process_with_a_plan_when_others_answer_the_same_station(RackKind otherKind)
    {
        await using var s = await SiteAsync();
        var (_, version) = await s.Kit.CreateProcessAsync("T-OTHER", RequestType.PickupRequest, otherKind, ["E1"], new("s1", [Move("s1", 1, "Pickup", "Request", "Candidates", "done", [Dest(1, "E2")]), Done()]));
        await s.Kit.PublishAsync(version);                                                                     // no RCS plan: it cannot run on the real RCS
        var (order, _) = await RequestedAsync(s);
        Assert.Equal("T-E1E2", order.ProcessCode);
        Assert.Equal(1, s.Rcs.Count("genAgvSchedulingTask"));
    }

    [Theory]
    [InlineData("1", "Rejected")]
    [InlineData("6", "Unknown")]   // CR-085: "request number already exists" is not a success
    public async Task A_refused_continueTask_is_held_and_a_restart_sends_nothing_again(string code, string state)
    {
        await using var s = await SiteAsync();
        var (order, leg) = await RequestedAsync(s);
        await s.Callback(leg.AgvRequestCode, "applyToAgv", "E1_1");
        s.Rcs.NextContinueCode = code;
        await s.Signal("E1", Ready, "1");
        var held = (await s.View(leg.Id))!.Phases[0];
        Assert.Equal(("Continuing", state), (held.Stage, held.ContinueState));
        for (var i = 0; i < 3; i++) { s.H.Clock.Advance(TimeSpan.FromMinutes(1)); await s.H.TickAsync(); await s.Kit.TickAsync(); }
        Assert.Equal(1, s.Rcs.Count("continueTask"));
        Assert.Equal(leg.State, (await s.Kit.OrderAsync(order.Id)).Legs.Single().State);

        await s.H.RestartAsync();
        s.RealMode();
        for (var i = 0; i < 3; i++) { s.H.Clock.Advance(TimeSpan.FromMinutes(1)); await s.H.TickAsync(); await s.Kit.TickAsync(); }
        Assert.Equal(1, s.Rcs.Count("continueTask")); Assert.Equal(1, s.Rcs.Count("genAgvSchedulingTask"));
        // the stored step is still there; the Admin sends the same request again
        var again = (await s.View(leg.Id))!.Phases[0];
        await s.With(sp => sp.GetRequiredService<WCS.Application.RcsIntegration.RcsIntegrationService>().ResendContinueAsync(again.ContinueId!.Value, "checked on the RCS", "root"));
        s.H.Clock.Advance(TimeSpan.FromSeconds(5)); await s.H.TickAsync();
        Assert.Equal(2, s.Rcs.Count("continueTask"));
        Assert.Equal(Body(s, "continueTask", 0, "reqCode"), Body(s, "continueTask", 1, "reqCode"));
        await s.Callback(leg.AgvRequestCode, "release", "E1_1");
        s.Activate();                                                                                        // the simulation is off after a restart until an Admin switches it on
        Assert.Equal("MISSION_COMPLETED", (await s.Signal("E1", Done, "2")).Code);
    }

    [Fact]
    public async Task A_PLC_failure_changes_no_inventory_and_missing_callbacks_can_be_recorded_by_an_Admin()
    {
        await using var s = await SiteAsync();
        var (order, leg) = await RequestedAsync(s);
        Task<LegPlanView> Manual(LegPhase p, string action) => s.With(sp => sp.GetRequiredService<RcsPlanHandshake>().ManualAsync(Admin, leg.Id, p, action, "seen on site"));
        Assert.Equal("RCS_PLAN_ACTION_INVALID", (await Assert.ThrowsAsync<AppException>(() => Manual(LegPhase.Pick, "left"))).Code);
        await Manual(LegPhase.Pick, "arrived");
        Assert.Equal(PlcSignalNames.RequestPick, s.Register("E1"));
        Assert.Equal(0, s.Rcs.Count("continueTask"));                                                          // a manual record never sends
        await s.Signal("E1", Ready, "1");
        await Manual(LegPhase.Pick, "left");
        Assert.Equal("MISSION_FAILED", (await s.Signal("E1", Done, "1")).Code);
        Assert.Null((await s.Kit.OrderAsync(order.Id)).Legs.Single().PickConfirmedAt);
        Assert.Equal("SIGNAL_NOT_EXPECTED", (await s.Signal("E1", Done, "2")).Code);
        await Manual(LegPhase.Pick, "retry");
        Assert.Equal("MISSION_COMPLETED", (await s.Signal("E1", Done, "2")).Code);
        Assert.NotNull((await s.Kit.OrderAsync(order.Id)).Legs.Single().PickConfirmedAt);
        Assert.Equal(1, s.Rcs.Count("continueTask"));
    }

    [Fact]
    public async Task With_an_enabled_plan_the_missing_mappings_of_other_flows_are_warnings_when_switching_to_Real()
    {
        await using var s = await SiteAsync(savePlan: false);
        s.H.Services.GetRequiredService<IExecutionModeProvider>().Update(new ExecutionModeSnapshot(ExecutionMode.Simulator, true, false, null, s.H.Clock.UtcNow, "t"));
        Task<ModeReadiness> Check() => s.With(sp => sp.GetRequiredService<IExecutionModeService>().ReadinessAsync(ExecutionMode.Real));
        var without = await Check();
        Assert.False(without.CanSwitch);
        Assert.Contains(without.Conditions, c => c is { Code: "LOCATION_MAPPING", Ok: false, Warning: false });
        await s.With(sp => sp.GetRequiredService<RcsPlanService>().SaveAsync(Admin, "T-E1E2", true, Plan));
        var with = await Check();
        Assert.True(with.CanSwitch, string.Join(" | ", with.Conditions.Where(c => !c.Ok && !c.Warning).Select(c => c.Code + " " + c.Message)));
        Assert.Contains(with.Conditions, c => c is { Code: "LOCATION_MAPPING", Ok: false, Warning: true });
    }

    [Fact]
    public async Task A_plan_is_saved_by_an_Admin_only_for_a_process_with_one_fixed_route()
    {
        await using var s = await SiteAsync(savePlan: false);
        Task<RcsPlanView> Save(string code, RcsPlanDefinition p, ActorInfo? who = null) => s.With(sp => sp.GetRequiredService<RcsPlanService>().SaveAsync(who ?? Admin, code, true, p));
        Assert.Equal("RCS_DIAG_ADMIN_ONLY", (await Assert.ThrowsAsync<AppException>(() => Save("T-E1E2", Plan, new(Guid.NewGuid(), "op", UserRole.Operator)))).Code);
        Assert.Equal("RCS_PLAN_TASKTYP", (await Assert.ThrowsAsync<AppException>(() => Save("T-E1E2", Plan with { TaskTyp = "" }))).Code);
        Assert.Equal("RCS_PLAN_INVALID", (await Assert.ThrowsAsync<AppException>(() => Save("T-E1E2", Plan with { Drop = Plan.Drop with { TaskSeq = "2" } }))).Code);
        var (_, two) = await s.Kit.CreateProcessAsync("T-TWO", RequestType.PickupRequest, RackKind.Full, ["A1"], new("s1", [Move("s1", 1, "Pickup", "Request", "Candidates", "done", [Dest(1, "B1"), Dest(2, "B2")]), Done()]));
        await s.Kit.PublishAsync(two);
        Assert.Equal("RCS_PLAN_POSITIONS_MISSING", (await Assert.ThrowsAsync<AppException>(() => Save("T-TWO", Plan))).Code);
        await s.Kit.CreateProcessAsync("T-DRAFT", RequestType.PickupRequest, RackKind.Full, ["A2"], new("s1", [Move("s1", 1, "Pickup", "Request", "Candidates", "done", [Dest(1, "B1")]), Done()]));
        Assert.Equal("RCS_PLAN_NOT_PUBLISHED", (await Assert.ThrowsAsync<AppException>(() => Save("T-DRAFT", Plan))).Code);   // CR-095
        await Save("T-E1E2", Plan);
    }
}
