using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using WCS.Application.Common;
using WCS.Application.Routing;
using WCS.Domain.Common;
using WCS.Domain.Inventory;
using WCS.Domain.Routing;
using WCS.Tests.Support;

namespace WCS.Tests.Integration;

/// <summary>CR-144: an Admin closes an order that waits for reconciliation. Real PostgreSQL and the real engine; nothing is sent to a real RCS.</summary>
[Collection("Database")]
public class Cr144CloseReconcileTests(DatabaseFixture fixture)
{
    private static readonly Dictionary<string, string?> ReceiveRule = new() { ["RouteEngine:RequireReceiveRequest"] = "true" };

    private static async Task CleanAsync(RoutingKit kit) { await Task.Delay(1500); await kit.H.Db(db => db.PlcWriteRecords.ExecuteDeleteAsync()); }

    private static async Task<Guid> ReconcileOrderAsync(RoutingKit kit, string key, string station)
    {
        await kit.H.StockAsync(station, RackKind.Full, 1);
        var id = (await kit.StartAsync(key, station, RequestType.PickupRequest, RackKind.Full, "PH2-05")).Order.Id;
        await kit.H.Db(async db =>
        {
            var o = await db.TransportOrders.Include(x => x.Legs).SingleAsync(x => x.Id == id);
            o.TransitionTo(OrderState.ReconciliationRequired, "test: cancel not confirmed by the RCS", WaitKind.None, kit.H.Clock.UtcNow);
            await db.SaveChangesAsync();
            return 0;
        });
        return id;
    }

    private static Task<WCS.Application.Routing.OrderDto> CloseAsync(RoutingKit kit, Guid id, string outcome, string reason, bool confirmed = true) =>
        kit.H.Scoped(sp => sp.GetRequiredService<IRouteEngine>().CloseReconciliationAsync(id, outcome, reason, confirmed, "admin"));

    [Theory]
    [InlineData("Cancel", OrderState.Cancelled)]
    [InlineData("Fail", OrderState.Failed)]
    [InlineData("Complete", OrderState.Completed)]
    public async Task Each_outcome_closes_the_order_and_its_legs_without_touching_the_stock(string outcome, OrderState expected)
    {
        await using var kit = await Cr073RackExchangeTests.ReadyKitAsync(fixture, ReceiveRule);
        var id = await ReconcileOrderAsync(kit, "close-" + outcome, "A4");
        var racks = await kit.H.Db(db => db.Racks.CountAsync());

        var dto = await CloseAsync(kit, id, outcome, "AMR checked on site and on the RCS");

        Assert.Equal(expected.ToString(), dto.State.ToString());
        Assert.All(await kit.H.Db(db => db.TransportLegs.Where(l => l.OrderId == id).ToListAsync()), l => Assert.True(l.IsTerminal));
        Assert.Equal(0, await kit.H.Db(db => db.Reservations.CountAsync(r => r.Status == ReservationStatus.Active)));
        Assert.Equal(racks, await kit.H.Db(db => db.Racks.CountAsync()));   // no rack moved, no stock changed
        Assert.Contains(await kit.H.Db(db => db.RoutingEvents.Where(e => e.OrderId == id).Select(e => e.Kind).ToListAsync()), k => k == "RECONCILE_ORDER_CLOSED");
        await CleanAsync(kit);
    }

    [Fact]
    public async Task A_reason_and_the_confirmation_are_required_and_only_a_reconciliation_order_can_be_closed()
    {
        await using var kit = await Cr073RackExchangeTests.ReadyKitAsync(fixture, ReceiveRule);
        var id = await ReconcileOrderAsync(kit, "close-guard", "A4");

        Assert.Equal("REASON_REQUIRED", (await Assert.ThrowsAsync<AppException>(() => CloseAsync(kit, id, "Cancel", "  "))).Code);
        Assert.Equal("CONFIRMATION_REQUIRED", (await Assert.ThrowsAsync<AppException>(() => CloseAsync(kit, id, "Cancel", "x", confirmed: false))).Code);
        Assert.Equal("OUTCOME_INVALID", (await Assert.ThrowsAsync<AppException>(() => CloseAsync(kit, id, "Delete", "x"))).Code);
        Assert.Equal(OrderState.ReconciliationRequired, (await kit.OrderAsync(id)).State);   // nothing changed

        await CloseAsync(kit, id, "Cancel", "checked");
        Assert.Equal("ORDER_NOT_IN_RECONCILIATION", (await Assert.ThrowsAsync<AppException>(() => CloseAsync(kit, id, "Cancel", "again"))).Code);   // closed once only

        await kit.H.StockAsync("A3", RackKind.Full, 1);
        var open = (await kit.StartAsync("close-open", "A3", RequestType.PickupRequest, RackKind.Full, "PH2-05")).Order.Id;
        Assert.Equal("ORDER_NOT_IN_RECONCILIATION", (await Assert.ThrowsAsync<AppException>(() => CloseAsync(kit, open, "Cancel", "x"))).Code);   // a normal order is cancelled the normal way
        await CleanAsync(kit);
    }
}
