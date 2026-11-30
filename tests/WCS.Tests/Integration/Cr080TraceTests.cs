using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using WCS.Application.Abstractions;
using WCS.Application.Config;
using WCS.Application.RcsIntegration;
using WCS.Application.RealDispatch;
using WCS.Application.Routing;
using WCS.Application.Services;
using WCS.Domain.Common;
using WCS.Domain.Locations;
using WCS.Domain.Routing;
using WCS.Infrastructure.Simulation;
using WCS.Tests.Support;
using Xunit;
using static WCS.Tests.Support.RoutingKit;

namespace WCS.Tests.Integration;

/// <summary>CR-080 execution timeline: against the MOCK RCS and the Simulator only.</summary>
[Collection("Database")]
public sealed class Cr080TraceTests(DatabaseFixture fixture)
{
    private const string Token = "tok-secret-9";

    private async Task<(Harness H, MockRcsServer Rcs)> RealAsync()
    {
        var rcs = await MockRcsServer.StartAsync(Token);
        rcs.GeneratedTaskIdPrefix = "RCSID";
        var cfg = new Dictionary<string, string?>
        {
            ["Rcs:RealDispatch:Enabled"] = "true", ["Rcs:RealDispatch:TimeoutSeconds"] = "5",
            ["Rcs:RealDispatch:Processes:Bp05:TaskTyp"] = "F01", ["Rcs:RealDispatch:Processes:Bp05:PositionPath:0"] = "Source", ["Rcs:RealDispatch:Processes:Bp05:PositionPath:1"] = "Request",
            ["Rcs:RealDispatch:Callback:Enabled"] = "true", ["Rcs:RealDispatch:Callback:SharedSecret"] = "cb", ["Rcs:Dispatch:Mode"] = "RcsManaged",
        };
        foreach (var code in new[] { "A1", "A2", "B1", "B2", "F1", "F2", "F3", "F4", "F5" })
        { cfg[$"Rcs:RealDispatch:Locations:{code}:PositionCode"] = "P-" + code; cfg[$"Rcs:RealDispatch:Locations:{code}:Type"] = "00"; }
        var h = await Harness.CreateAsync(fixture, null, cfg);
        await h.SeedStandardAsync(bufferCapacity: 20);
        await h.StockAsync("F1", RackKind.Full, 3);
        await h.Scoped(sp => sp.GetRequiredService<ConnectionConfigService>().UpdateRcsAsync(
            new UpdateRcsCommand(true, new RcsSettings("MockRCS", "127.0.0.1", rcs.Port, "http://127.0.0.1", ConnectionOptions.AuthToken, null, 5000), null, false, Token, false, "test")));
        return (h, rcs);
    }

    private static T Trace<T>(Harness h, Func<ITraceQuery, Task<T>> read) => h.Scoped(sp => read(sp.GetRequiredService<ITraceQuery>())).GetAwaiter().GetResult();
    private static Task<RcsCallbackResult> Callback(Harness h, string req, string method, string task, string position = "E1_1") =>
        h.Scoped(sp => sp.GetRequiredService<RcsCallbackService>().HandleAsync($$"""{"reqCode":"{{req}}","method":"{{method}}","robotCode":"34296","taskCode":"{{task}}","currentPositionCode":"{{position}}","tokenCode":"{{Token}}"}""", default, "10.0.0.9"));
    private static Task Signal(Harness h, Guid task, SignalKind kind) => h.Scoped(sp => sp.GetRequiredService<ITaskOrchestrator>().HandleSignalAsync(new TaskSignal(kind, task, Source: ConfirmationSource.Operator, User: "operator")));

    [Fact]
    public async Task One_timeline_holds_requests_responses_callbacks_the_continue_decision_and_before_after_values()
    {
        var (h, rcs) = await RealAsync(); await using var _h = h; await using var _r = rcs;
        var t = (await h.CreateTaskAsync("BP05", "F5", "trace1")).Task;
        var rcsId = (await h.GetTaskAsync(t.Id)).RcsTaskCode!;
        await Callback(h, "c-start", "start", rcsId);
        await Callback(h, "c-move", "Move", rcsId);
        await Callback(h, "c-release", "release", rcsId);
        await Callback(h, "c-release", "release", rcsId);                                            // received again
        await Callback(h, "c-odd", "someNewMethod", rcsId);
        rcs.NextContinueCode = "1";
        await Signal(h, t.Id, SignalKind.PickConfirmed);
        await Callback(h, "c-lost", "Move", "NOBODY-1");

        var line = Trace(h, q => q.ForTaskAsync(t.Id, null, null))!;
        Assert.Equal(line.Events.OrderBy(e => e.At).Select(e => e.Id), line.Events.Select(e => e.Id));
        Assert.Contains(line.Events, e => e.Category == "RcsRequest" && e.Type == "Create Task");
        Assert.Contains(line.Events, e => e.Category == "RcsResponse" && e.Type == "Create Task Response" && e.Summary.StartsWith("HTTP 200"));
        foreach (var method in new[] { "Move", "release", "someNewMethod" }) Assert.Contains(line.Events, e => e.Category == "RcsCallback" && e.Type == method && e.Summary.Contains("changed nothing"));
        Assert.Contains(line.Events, e => e.Category == "RcsCallback" && e.Type == "start" && e.Summary.Contains("changed the task"));
        Assert.Contains(line.Events, e => e.Category == "RcsCallback" && e.Result == "Duplicate");
        Assert.Contains(line.Events, e => e.Category == "Trigger" && e.Result == "Rejected" && e.Level == "error");
        Assert.Contains(line.Events, e => e.Category == "DataChange" && e.Type == "TransportTask StatusChanged" && e.Source == "RCS Callback");
        Assert.Contains(line.Events, e => e.Category == "DataChange" && e.Type == "Reservation Created");
        Assert.Contains(line.Events, e => e.Category == "DataChange" && e.Type.StartsWith("Rack "));
        Assert.Contains(rcsId, line.Identifiers["rcsTaskIds"]); Assert.Contains("34296", line.Identifiers["robotCodes"]);
        Assert.DoesNotContain(line.Events, e => e.Summary.Contains("NOBODY-1"));

        var create = Trace(h, q => q.DetailAsync(line.Events.First(e => e.Category == "RcsRequest" && e.Type == "Create Task").Id))!;
        Assert.Contains("reqCode", create.Blocks[0].Text); Assert.EndsWith("genAgvSchedulingTask", create.Fields["endpoint"]);
        var release = Trace(h, q => q.DetailAsync(line.Events.First(e => e.Id.StartsWith("callback:") && e.Type == "release").Id))!;
        Assert.Contains("E1_1", release.Blocks.Single(b => b.Label == "rawBody").Text); Assert.Contains("\"code\": \"0\"", release.Blocks.Single(b => b.Label == "wcsResponse").Text);
        Assert.Equal("false", release.Fields["changedBusiness"]); Assert.Equal("1", release.Fields["repeats"]); Assert.Equal("10.0.0.9", release.Fields["source"]);
        var change = Trace(h, q => q.DetailAsync(line.Events.First(e => e.Type == "TransportTask StatusChanged").Id))!;
        Assert.Contains("before", change.Blocks[0].Text); Assert.Contains("after", change.Blocks[0].Text);
        var held = Trace(h, q => q.DetailAsync(line.Events.First(e => e.Id.StartsWith("continue:")).Id))!;
        Assert.Equal("1", held.Fields["rcsCode"]); Assert.Contains(held.Blocks, b => b.Label.StartsWith("Continue Task Response"));

        foreach (var e in line.Events)
        {
            var d = Trace(h, q => q.DetailAsync(e.Id)); Assert.NotNull(d);
            Assert.All(d!.Blocks, b => Assert.DoesNotContain(Token, b.Text));
        }

        var reqCode = held.Fields["reqCode"]!;
        foreach (var search in new[] { rcsId, reqCode, "c-release", "34296", t.Id.ToString(), "trace1" })
            Assert.Contains(Trace(h, q => q.SearchAsync(search)), x => x.OwnerType == "Task" && x.OwnerId == t.Id);
        var lost = Assert.Single(Trace(h, q => q.SearchAsync("NOBODY-1")), x => x.OwnerType == "Callback");
        Assert.NotNull(Trace(h, q => q.DetailAsync(lost.EventId!)));

        var later = Trace(h, q => q.ForTaskAsync(t.Id, h.Clock.UtcNow.AddHours(1), null))!;
        Assert.Empty(later.Events);
    }

    [Fact]
    public async Task A_simulated_order_shows_signals_station_transactions_and_what_changed_on_leg_rack_and_reservation()
    {
        await using var kit = await RoutingKit.CreateAsync(fixture);
        var (_, deliver) = await kit.CreateProcessAsync("T-DROP", RequestType.DeliveryRequest, RackKind.Empty, ["A2"],
            new("s1", [Move("s1", 1, "Delivery", "Candidates", "Request", "done", [Src(1, "B2")]), Done()]));
        await kit.PublishAsync(deliver);
        await kit.With(sp => { sp.GetRequiredService<AmrExecutionSimulator>().Configure(true, 100); return Task.FromResult(0); });
        await kit.H.StockAsync("B2", RackKind.Empty, 1);
        var sent = (await kit.With(async sp => await sp.GetRequiredService<PlcSignalHandshake>().ReceiveAsync("A2", "PLC-T1", "A2", "PLC_MissionRequest", null, "2")))!;
        Assert.True(sent.Result == "Accepted", sent.Code + ": " + sent.Detail);
        var orderId = sent.OrderId!.Value;
        var order = await kit.OrderAsync(orderId);
        var leg = order.Legs.Single();
        await kit.PickAsync(leg.Id); await kit.DropAsync(leg.Id);

        Timeline line = null!;
        for (var i = 0; i < 100; i++)
        {
            line = (await kit.With(sp => sp.GetRequiredService<ITraceQuery>().ForOrderAsync(orderId, null, null)))!;
            if (line.Events.Any(e => e.Type == "SIM_SIGNAL")) break;
            await Task.Delay(100);                                                                   // the PLC log is written in the background
        }
        var signal = line.Events.First(e => e.Type == "SIM_SIGNAL");
        Assert.Equal("Simulator", signal.Source); Assert.Equal("PlcSignal", signal.Category); Assert.Equal("exact", signal.Correlation);
        Assert.Contains(line.Events, e => e.Type == "STATION_TRANSACTION");
        foreach (var type in new[] { "TransportOrder Created", "TransportLeg Created", "TransportLeg StatusChanged", "Rack StatusChanged", "Reservation Created", "Reservation StatusChanged" })
            Assert.Contains(line.Events, e => e.Type == type);
        Assert.Contains(line.Events, e => e.Category == "DataChange" && e.Type == "PickConfirmed");
        var rack = (await kit.With(sp => sp.GetRequiredService<ITraceQuery>().DetailAsync(line.Events.First(e => e.Type == "Rack StatusChanged").Id)))!;
        Assert.Contains("\"field\": \"Status\"", rack.Blocks[0].Text);
    }
}
