using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using WCS.Application.Routing;
using WCS.Domain.Common;
using WCS.Domain.Routing;
using WCS.Infrastructure.Simulation;
using WCS.Tests.Support;
using static WCS.Tests.Support.RoutingKit;

namespace WCS.Tests.Integration;

/// <summary>
/// CR-077: the signal-level PLC simulation. Real PostgreSQL, real route engine and AMR simulation; the PLC is played by the test one value at a time. No PLC, RCS or AMR is contacted.
/// </summary>
[Collection("Database")]
public class Cr077PlcSignalHandshakeTests(DatabaseFixture fixture)
{
    private const string Request = "PLC_MissionRequest", Ready = "PLC_ReaddyTranfer", Done = "PLC_MissionCompleted";

    private sealed class RealModeGate : WCS.Application.Abstractions.IExecutionModeGate
    {
        public Task<WCS.Domain.Rcs.ExecutionMode> ModeForNewWorkAsync(CancellationToken ct = default) => Task.FromResult(WCS.Domain.Rcs.ExecutionMode.Real);
    }

    private async Task<RoutingKit> KitAsync(Action<IServiceCollection>? more = null)
    {
        var kit = await RoutingKit.CreateAsync(fixture, more: more);
        var (_, pick) = await kit.CreateProcessAsync("T-PICK", RequestType.PickupRequest, RackKind.Full, ["A1"], new("s1", [Move("s1", 1, "Pickup", "Request", "Candidates", "done", [Dest(1, "B1")], "AfterPick"), Done()]));
        await kit.PublishAsync(pick);
        var (_, deliver) = await kit.CreateProcessAsync("T-DROP", RequestType.DeliveryRequest, RackKind.Empty, ["A2"], new("s1", [Move("s1", 1, "Delivery", "Candidates", "Request", "done", [Src(1, "B2")]), Done()]));
        await kit.PublishAsync(deliver);
        await kit.With(sp => { sp.GetRequiredService<AmrExecutionSimulator>().Configure(true, 100); return Task.FromResult(0); });
        return kit;
    }

    private static Task<SignalEntry> SendAsync(RoutingKit kit, string station, string signal, string value, string? previous = null) => kit.With(async sp =>
        (await sp.GetRequiredService<PlcSignalHandshake>().ReceiveAsync(station, station.StartsWith('A') ? "PLC-T1" : "PLC-T2", station, signal, previous, value))!);

    private static Task<HandshakeSession?> SessionAsync(RoutingKit kit, string station) => kit.With(sp => Task.FromResult(sp.GetRequiredService<PlcHandshakeState>().At(station)));

    private static async Task RunAsync(RoutingKit kit, int steps)
    {
        for (var i = 0; i < steps; i++)
        {
            await kit.With(async sp => { await sp.GetRequiredService<AmrExecutionSimulator>().StepAsync(TimeSpan.FromMilliseconds(100)); return 0; });
            if (i % 5 == 4) await kit.TickAsync();
        }
    }

    private static async Task<HandshakeSession> UntilAsync(RoutingKit kit, string station, HandshakeStage stage)
    {
        for (var i = 0; i < 200; i++)
        {
            if (await SessionAsync(kit, station) is { } s && s.Stage == stage) return s;
            await RunAsync(kit, 1);
            if (i % 3 == 2) await kit.TickAsync();
        }
        throw new Xunit.Sdk.XunitException($"station {station} never reached {stage}: {(await SessionAsync(kit, station))?.Stage}");
    }

    private static Task<TransportOrder> OrderOfAsync(RoutingKit kit, Guid id) => kit.OrderAsync(id);

    [Fact]
    public async Task A_pick_goes_step_by_step_and_never_goes_on_without_the_right_signal()
    {
        await using var kit = await KitAsync();
        await kit.H.StockAsync("A1", RackKind.Full, 1);
        var request = await SendAsync(kit, "A1", Request, "1");
        Assert.True(request.Result == "Accepted", request.Code + ": " + request.Detail);
        Assert.StartsWith("SIM-A1-", request.RequestId);
        var id = request.OrderId!.Value;
        Assert.StartsWith(PlcSignalNames.RequestKeyPrefix, (await OrderOfAsync(kit, id)).RequestKey);

        // held value or the same value again: no second order
        Assert.Equal("Duplicate", (await SendAsync(kit, "A1", Request, "1", "1")).Result);
        Assert.Equal("STATION_REQUEST_OPEN", (await SendAsync(kit, "A1", Request, "1", "0")).Code);
        Assert.Equal(1, await kit.H.Db(d => d.TransportOrders.CountAsync()));
        // an answer sent before WCS waits for it does not count
        Assert.Equal("SIGNAL_NOT_EXPECTED", (await SendAsync(kit, "A1", Ready, "1")).Code);

        await UntilAsync(kit, "A1", HandshakeStage.WaitingReady);
        Assert.Equal(1, await kit.With(sp => Task.FromResult(sp.GetRequiredService<PlcHandshakeState>().Register("A1"))));
        await RunAsync(kit, 60);
        Assert.Equal(HandshakeStage.WaitingReady, (await SessionAsync(kit, "A1"))!.Stage);   // nothing goes on by itself
        Assert.Null((await OrderOfAsync(kit, id)).Legs.Single().PickConfirmedAt);
        Assert.Equal("WRONG_VALUE", (await SendAsync(kit, "A1", Ready, "2")).Code);
        Assert.Equal("INVALID_VALUE", (await SendAsync(kit, "A1", Ready, "7")).Code);
        await RunAsync(kit, 20);
        Assert.Equal(HandshakeStage.WaitingReady, (await SessionAsync(kit, "A1"))!.Stage);

        Assert.Equal("Accepted", (await SendAsync(kit, "A1", Ready, "1")).Result);
        await UntilAsync(kit, "A1", HandshakeStage.WaitingCompleted);
        Assert.Equal(3, await kit.With(sp => Task.FromResult(sp.GetRequiredService<PlcHandshakeState>().Register("A1"))));
        await RunAsync(kit, 40);
        var waiting = await OrderOfAsync(kit, id);
        Assert.Null(waiting.Legs.Single().PickConfirmedAt);                     // the inventory is not touched before "completed"
        Assert.NotNull(await kit.RackAtAsync("A1"));

        Assert.Equal("Accepted", (await SendAsync(kit, "A1", Done, "2")).Result);
        // the destination station hands shake too, with the Drop values
        await UntilAsync(kit, "B1", HandshakeStage.WaitingReady);
        Assert.NotNull((await OrderOfAsync(kit, id)).Legs.Single().PickConfirmedAt);
        Assert.Equal(4, await kit.With(sp => Task.FromResult(sp.GetRequiredService<PlcHandshakeState>().Register("B1"))));
        Assert.Equal("WRONG_VALUE", (await SendAsync(kit, "B1", Ready, "1")).Code);
        await SendAsync(kit, "B1", Ready, "2");
        await UntilAsync(kit, "B1", HandshakeStage.WaitingCompleted);
        Assert.Equal(6, await kit.With(sp => Task.FromResult(sp.GetRequiredService<PlcHandshakeState>().Register("B1"))));
        Assert.Null(await kit.RackAtAsync("B1"));
        await SendAsync(kit, "B1", Done, "2");
        for (var i = 0; i < 60 && (await OrderOfAsync(kit, id)).State != OrderState.Completed; i++) await RunAsync(kit, 5);
        Assert.Equal(OrderState.Completed, (await OrderOfAsync(kit, id)).State);
        Assert.NotNull(await kit.RackAtAsync("B1"));
        Assert.Null(await SessionAsync(kit, "B1"));

        // after the signal went back to 0 a new request counts again
        await kit.H.StockAsync("A1", RackKind.Full, 1);
        Assert.Equal("Accepted", (await SendAsync(kit, "A1", Request, "0", "1")).Result);
    }

    [Fact]
    public async Task A_delivery_request_hands_shake_at_the_source_first_and_a_failure_stops_without_touching_the_inventory()
    {
        await using var kit = await KitAsync();
        await kit.H.StockAsync("B2", RackKind.Empty, 1);
        var request = await SendAsync(kit, "A2", Request, "2");
        Assert.True(request.Result == "Accepted", request.Code + ": " + request.Detail);
        var id = request.OrderId!.Value;
        await UntilAsync(kit, "B2", HandshakeStage.WaitingReady);
        await SendAsync(kit, "B2", Ready, "1");
        await UntilAsync(kit, "B2", HandshakeStage.WaitingCompleted);
        Assert.Equal("MISSION_FAILED", (await SendAsync(kit, "B2", Done, "1")).Code);
        await RunAsync(kit, 40);
        var order = await OrderOfAsync(kit, id);
        Assert.Null(order.Legs.Single().PickConfirmedAt);
        Assert.NotNull(await kit.RackAtAsync("B2"));
        Assert.Equal(HandshakeStage.Failed, (await SessionAsync(kit, "B2"))!.Stage);
        Assert.Contains(await kit.TransactionsAsync(id), t => t.State == StationTransactionState.ReconciliationRequired);
        Assert.Equal("SIGNAL_NOT_EXPECTED", (await SendAsync(kit, "B2", Done, "2")).Code);
    }

    [Fact]
    public async Task In_Real_mode_a_simulated_signal_creates_nothing()
    {
        await using var kit = await KitAsync(s => s.AddScoped<WCS.Application.Abstractions.IExecutionModeGate, RealModeGate>());
        await kit.H.StockAsync("A1", RackKind.Full, 1);
        var r = await SendAsync(kit, "A1", Request, "1");
        Assert.Equal("Rejected", r.Result); Assert.Equal(SimulationCodes.RealMode, r.Code);
        Assert.Equal(0, await kit.H.Db(d => d.TransportOrders.CountAsync()));
    }

    [Fact]
    public async Task Requests_that_cannot_be_served_are_refused_with_the_reason_and_create_nothing()
    {
        await using var kit = await KitAsync();
        Assert.Equal("RACK_NOT_AT_STATION", (await SendAsync(kit, "A1", Request, "1")).Code);
        Assert.Equal("PROCESS_NOT_FOUND", (await SendAsync(kit, "B1", Request, "1")).Code);
        Assert.Equal("PLC_ERROR_NOT_DEFINED", (await SendAsync(kit, "A1", Request, "10")).Code);
        Assert.Equal("INVALID_VALUE", (await SendAsync(kit, "A1", Request, "3")).Code);
        await kit.H.StockAsync("A2", RackKind.Empty, 1);
        Assert.Equal("STATION_OCCUPIED", (await SendAsync(kit, "A2", Request, "2")).Code);
        await kit.With(sp => { sp.GetRequiredService<AmrExecutionSimulator>().Configure(false, 1); return Task.FromResult(0); });
        Assert.Equal("AMR_SIMULATION_OFF", (await SendAsync(kit, "A1", Request, "1")).Code);
        Assert.Equal(0, await kit.H.Db(d => d.TransportOrders.CountAsync()));
    }
}
