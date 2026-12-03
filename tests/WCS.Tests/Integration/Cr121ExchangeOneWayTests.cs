using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using WCS.Application.Routing;
using WCS.Domain.Common;
using WCS.Domain.Routing;
using WCS.Tests.Support;

namespace WCS.Tests.Integration;

/// <summary>
/// CR-121 (project owner 2026-12-03): A3/A4 &lt;-&gt; D1/D2. Both stations give a rack (1 and 1): the CR-073 exchange, preferred. One station gives a rack (1) and the other asks to receive one (2):
/// one AMR carries that rack one way. A request alone waits. Real PostgreSQL, real seeders and route engine, SIMULATOR dispatcher, the receive rule of the deployment on.
/// </summary>
[Collection("Database")]
public class Cr121ExchangeOneWayTests(DatabaseFixture fixture)
{
    private static readonly Dictionary<string, string?> ReceiveRule = new() { ["RouteEngine:RequireReceiveRequest"] = "true" };

    private Task<RoutingKit> KitAsync() => Cr073RackExchangeTests.ReadyKitAsync(fixture, ReceiveRule);

    private static async Task<TransportOrder> FullAsync(RoutingKit kit, string at = "A3", string key = "full") =>
        await kit.OrderAsync((await kit.StartAsync(key, at, RequestType.PickupRequest, RackKind.Full, "PH2-05")).Order.Id);

    private static async Task<TransportOrder> EmptyAsync(RoutingKit kit, string at = "D1", string key = "empty") =>
        await kit.OrderAsync((await kit.StartAsync(key, at, RequestType.PickupRequest, RackKind.Empty, "PH2-06")).Order.Id);

    /// <summary>PLC_MissionRequest = 2 at a station, through the same handshake as the PLC.</summary>
    private static Task<SignalEntry> AskAsync(RoutingKit kit, string at) =>
        kit.With(async sp => (await sp.GetRequiredService<PlcSignalHandshake>().ReceiveAsync(at, "PLC-SIM", at, "PLC_MissionRequest", "0", "2"))!);

    private static async Task CarryAsync(RoutingKit kit, TransportOrder order, string from, string to)
    {
        var leg = (await kit.OrderAsync(order.Id)).Legs.Single();
        await kit.PickAsync(leg.Id); await kit.ExitAsync(leg.Id, from);
        await kit.DropAsync(leg.Id); await kit.ExitAsync(leg.Id, to); await kit.TickAsync();
    }

    [Fact]
    public async Task A3_gives_a_full_rack_and_D1_asks_to_receive_one_the_rack_goes_one_way_and_the_request_is_closed()
    {
        await using var kit = await KitAsync();
        await kit.H.StockAsync("A3", RackKind.Full, 1);
        var full = await FullAsync(kit);
        Assert.Equal(OrderState.Waiting, full.State); Assert.StartsWith("EXCHANGE_NO_PARTNER", full.StateReason); Assert.Empty(full.Legs);   // alone: nothing moves

        var ask = await AskAsync(kit, "D1");
        Assert.True(ask.Result == "Accepted", ask.Code + ": " + ask.Detail); Assert.Equal("RECEIVE_REQUEST_RECORDED", ask.Code);
        await kit.TickAsync();
        var running = await kit.OrderAsync(full.Id);
        Assert.Null(running.ExchangeId);                                                    // not an exchange
        var leg = Assert.Single(running.Legs);
        Assert.Equal("A3", leg.SourceLocationCode); Assert.Equal("D1", leg.DestinationLocationCode);   // destination known and reserved before the pick
        Assert.Equal(0, await kit.H.Db(d => d.TransportOrders.CountAsync(o => o.ProcessCode == "PH2-06")));

        await CarryAsync(kit, full, "A3", "D1");
        Assert.Equal(OrderState.Completed, (await kit.OrderAsync(full.Id)).State);
        Assert.Equal(RackStatus.Full, (await kit.RackAtAsync("D1"))!.Status);
        Assert.Null(await kit.RackAtAsync("A3"));
        Assert.Equal(1, await kit.H.Db(d => d.StationReceiveRequests.CountAsync(r => r.LocationCode == "D1" && r.FulfilledByOrderId == full.Id)));
    }

    [Fact]
    public async Task D2_gives_an_empty_rack_and_A4_asks_to_receive_one_the_rack_goes_one_way()
    {
        await using var kit = await KitAsync();
        await kit.H.StockAsync("D2", RackKind.Empty, 1);
        Assert.Equal("RECEIVE_REQUEST_RECORDED", (await AskAsync(kit, "A4")).Code);         // asking first is the same as asking later
        var empty = await EmptyAsync(kit, "D2");
        var leg = Assert.Single(empty.Legs);
        Assert.Null(empty.ExchangeId);
        Assert.Equal("D2", leg.SourceLocationCode); Assert.Equal("A4", leg.DestinationLocationCode);

        await CarryAsync(kit, empty, "D2", "A4");
        Assert.Equal(OrderState.Completed, (await kit.OrderAsync(empty.Id)).State);
        Assert.Equal(RackStatus.Empty, (await kit.RackAtAsync("A4"))!.Status);
    }

    [Fact]
    public async Task When_both_stations_give_a_rack_the_exchange_runs_even_if_another_station_asks_to_receive()
    {
        await using var kit = await KitAsync();
        await kit.H.StockAsync("A3", RackKind.Full, 1); await kit.H.StockAsync("D1", RackKind.Empty, 1);
        Assert.Equal("RECEIVE_REQUEST_RECORDED", (await AskAsync(kit, "D2")).Code);
        var empty = await EmptyAsync(kit);                                                  // D1 gives first: A3/A4 did not ask, so it waits
        Assert.Empty(empty.Legs); Assert.StartsWith("EXCHANGE_NO_PARTNER", empty.StateReason);
        var full = await FullAsync(kit);                                                    // A3 gives too: exchange preferred over the one way to D2
        await kit.TickAsync();
        full = await kit.OrderAsync(full.Id); empty = await kit.OrderAsync(empty.Id);
        Assert.NotNull(full.ExchangeId); Assert.Equal(full.ExchangeId, empty.ExchangeId);
        Assert.Null(full.Legs.Single().DestinationLocationCode);                           // the CR-073 exchange: destinations after both picks
        Assert.Null(await kit.H.Db(d => d.StationReceiveRequests.Where(r => r.LocationCode == "D2").Select(r => r.FulfilledAt).SingleAsync()));   // D2 still asks
    }

    [Fact]
    public async Task A_station_that_asks_to_receive_creates_no_order_and_without_a_giving_station_nothing_moves()
    {
        await using var kit = await KitAsync();
        Assert.Equal("RECEIVE_REQUEST_RECORDED", (await AskAsync(kit, "A3")).Code);
        Assert.Equal("RECEIVE_REQUEST_RECORDED", (await AskAsync(kit, "D1")).Code);
        await kit.TickAsync();
        Assert.Equal(0, await kit.H.Db(d => d.TransportOrders.CountAsync()));
        Assert.Equal(0, await kit.H.Db(d => d.Reservations.CountAsync()));
    }

    [Fact]
    public async Task During_a_running_exchange_a_one_way_trip_is_not_refused_as_busy_it_keeps_its_queue_place_and_starts_after()
    {
        await using var kit = await KitAsync();
        await kit.H.StockAsync("A4", RackKind.Full, 1); await kit.H.StockAsync("D2", RackKind.Empty, 1); await kit.H.StockAsync("A3", RackKind.Full, 1);
        var xFull = await FullAsync(kit, "A4", "x-full"); var xEmpty = await EmptyAsync(kit, "D2", "x-empty");
        xFull = await kit.OrderAsync(xFull.Id); xEmpty = await kit.OrderAsync(xEmpty.Id);
        Assert.NotNull(xFull.ExchangeId);
        Assert.Equal("RECEIVE_REQUEST_RECORDED", (await AskAsync(kit, "D1")).Code);
        var full = await FullAsync(kit);
        await kit.TickAsync();
        full = await kit.OrderAsync(full.Id);
        Assert.Equal(WaitKind.QueueBehind, full.WaitKind);                                  // CR-040 FIFO of its queue scope (CR-073 "one exchange at a time" does not apply)
        Assert.Empty(full.Legs);

        var a = xFull.Legs.Single(); var d = xEmpty.Legs.Single();                          // the running exchange finishes
        await kit.PickAsync(a.Id); await kit.ExitAsync(a.Id, "A4"); await kit.PickAsync(d.Id); await kit.ExitAsync(d.Id, "D2"); await kit.TickAsync();
        await kit.DropAsync(a.Id); await kit.DropAsync(d.Id); await kit.ExitAsync(a.Id, "D2"); await kit.ExitAsync(d.Id, "A4"); await kit.TickAsync();
        Assert.Equal(OrderState.Completed, (await kit.OrderAsync(xFull.Id)).State);
        await kit.TickAsync();
        full = await kit.OrderAsync(full.Id);
        Assert.Null(full.ExchangeId);
        Assert.Equal("D1", Assert.Single(full.Legs).DestinationLocationCode);
    }
}
