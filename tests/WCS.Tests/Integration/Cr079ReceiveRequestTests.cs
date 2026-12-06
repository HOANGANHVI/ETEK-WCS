using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using WCS.Application.Routing;
using WCS.Domain.Common;
using WCS.Domain.Locations;
using WCS.Domain.Routing;
using WCS.Tests.Support;
using static WCS.Tests.Support.RoutingKit;

namespace WCS.Tests.Integration;

/// <summary>CR-079: free stock never makes a PLC station a destination; only the station's own request to receive does. Real PostgreSQL and route engine, simulator dispatcher.</summary>
[Collection("Database")]
public class Cr079ReceiveRequestTests(DatabaseFixture fixture)
{
    private async Task<RoutingKit> KitAsync()
    {
        var kit = await RoutingKit.CreateAsync(fixture, extraConfig: new Dictionary<string, string?> { ["RouteEngine:RequireReceiveRequest"] = "true" });
        await kit.H.Db(async d => { d.Locations.Add(new Location("BUF", "buffer", LocationType.Buffer, 1, AllowedRackKind.Any, false, kit.H.Clock.UtcNow)); await d.SaveChangesAsync(); return 0; });
        var (_, push) = await kit.CreateProcessAsync("T-PUSH", RequestType.PickupRequest, RackKind.Full, ["A1", "A2"],
            new("s1", [Move("s1", 1, "Pickup", "Request", "Candidates", "done", [Dest(1, "B1"), Dest(1, "B2", order: 2), Dest(2, "BUF")], "AfterPick"), Done()]));
        await kit.PublishAsync(push);
        var (_, pull) = await kit.CreateProcessAsync("T-PULL", RequestType.DeliveryRequest, RackKind.Full, ["B1", "B2"],
            new("s1", [Move("s1", 1, "Delivery", "Candidates", "Request", "done", [Src(1, "A1"), Src(1, "A2", 2)]), Done()]));
        await kit.PublishAsync(pull);
        return kit;
    }

    private static async Task<TransportOrder> PushAsync(RoutingKit kit, string at = "A1", string key = "push") =>
        await kit.OrderAsync((await kit.StartAsync(key, at, RequestType.PickupRequest, RackKind.Full, "T-PUSH")).Order.Id);

    private static async Task<TransportOrder> AskAsync(RoutingKit kit, string at, string key = "ask") =>
        await kit.OrderAsync((await kit.StartAsync(key, at, RequestType.DeliveryRequest, RackKind.Full, "T-PULL")).Order.Id);

    private static async Task FinishAsync(RoutingKit kit, TransportOrder o)
    {
        var leg = (await kit.OrderAsync(o.Id)).Legs.Single();
        await kit.PickAsync(leg.Id); await kit.DropAsync(leg.Id); await kit.ExitAsync(leg.Id, leg.SourceLocationCode!); await kit.ExitAsync(leg.Id, leg.DestinationLocationCode!); await kit.TickAsync();
    }

    [Fact]
    public async Task Without_a_request_an_empty_station_is_not_a_destination_and_the_rack_goes_to_the_buffer()
    {
        await using var kit = await KitAsync();
        await kit.H.StockAsync("A1", RackKind.Full, 1);
        var order = await PushAsync(kit);
        Assert.Equal("BUF", order.Legs.Single().DestinationLocationCode);   // B1 and B2 are empty, but neither asked
    }

    [Fact]
    public async Task A_station_that_asked_gets_the_rack_and_its_own_request_is_closed_without_fetching_a_second_one()
    {
        await using var kit = await KitAsync();
        var ask = await AskAsync(kit, "B2");                               // no rack anywhere yet: the request waits
        Assert.Empty(ask.Legs);
        await kit.H.StockAsync("A1", RackKind.Full, 1);
        var push = await PushAsync(kit);
        Assert.Equal("B2", push.Legs.Single().DestinationLocationCode);     // B1 comes first in the list but did not ask
        await FinishAsync(kit, push);
        var served = await kit.OrderAsync(ask.Id);
        Assert.Equal(OrderState.Redirected, served.State); Assert.StartsWith("SERVED_BY_OTHER_ORDER", served.StateReason); Assert.Empty(served.Legs);
        Assert.NotNull(await kit.RackAtAsync("B2"));
        await kit.H.StockAsync("A2", RackKind.Full, 1); await kit.TickAsync();
        Assert.Empty((await kit.OrderAsync(ask.Id)).Legs);
        Assert.Equal("BUF", (await PushAsync(kit, "A2", "push-2")).Legs.Single().DestinationLocationCode);   // one request, one rack
    }

    [Fact]
    public async Task With_no_request_and_a_full_buffer_the_order_waits_without_taking_the_rack_until_a_station_asks()
    {
        await using var kit = await KitAsync();
        await kit.H.StockAsync("BUF", RackKind.Empty, 1); await kit.H.StockAsync("A1", RackKind.Full, 1);
        var push = await PushAsync(kit);
        await kit.TickAsync();
        push = await kit.OrderAsync(push.Id);
        Assert.Equal(OrderState.Waiting, push.State); Assert.Empty(push.Legs);                      // no AMR is sent, the rack stays at A1
        Assert.Contains("has not asked to receive", push.StateReason);
        Assert.NotNull(await kit.RackAtAsync("A1"));
        Assert.Equal(0, await kit.H.Db(d => d.Reservations.CountAsync()));

        var ask = await AskAsync(kit, "B1");                               // the request waits for the rack the waiting order brings: it fetches nothing itself
        Assert.Empty(ask.Legs);
        await kit.TickAsync();
        Assert.Equal("B1", (await kit.OrderAsync(push.Id)).Legs.Single().DestinationLocationCode);
        await FinishAsync(kit, push);
        Assert.Equal(OrderState.Redirected, (await kit.OrderAsync(ask.Id)).State);
    }

    [Fact]
    public async Task A_station_without_a_delivery_process_asks_with_its_PLC_signal_and_the_request_is_used_once()
    {
        await using var kit = await KitAsync();
        var (_, direct) = await kit.CreateProcessAsync("T-DIRECT", RequestType.PickupRequest, RackKind.Empty, ["A2"],
            new("s1", [Move("s1", 1, "Pickup", "Request", "Candidates", "done", [Dest(1, "C1")], "AfterPick"), Done()]));
        await kit.PublishAsync(direct);
        await kit.H.StockAsync("A2", RackKind.Empty, 1);
        var order = await kit.OrderAsync((await kit.StartAsync("d", "A2", RequestType.PickupRequest, RackKind.Empty, "T-DIRECT")).Order.Id);
        Assert.Empty(order.Legs);                                           // C1 is empty but silent

        Task<SignalEntry> Ask() => kit.With(async sp => (await sp.GetRequiredService<PlcSignalHandshake>().ReceiveAsync("C1", "PLC-T2", "C1", "PLC_MissionRequest", "0", "2"))!);
        var first = await Ask();
        Assert.True(first.Result == "Accepted", first.Code + ": " + first.Detail); Assert.Equal("RECEIVE_REQUEST_RECORDED", first.Code);
        Assert.Equal("RECEIVE_REQUEST_OPEN", (await Ask()).Code);
        await kit.TickAsync();
        Assert.Equal("C1", (await kit.OrderAsync(order.Id)).Legs.Single().DestinationLocationCode);
        await FinishAsync(kit, order);
        Assert.Equal(1, await kit.H.Db(d => d.StationReceiveRequests.CountAsync(r => r.FulfilledByOrderId == order.Id)));
    }
}
