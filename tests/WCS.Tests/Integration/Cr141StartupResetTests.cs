using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using WCS.Application.Common;
using WCS.Application.Startup;
using WCS.Domain.Common;
using WCS.Domain.Inventory;
using WCS.Domain.Routing;
using WCS.Tests.Support;

namespace WCS.Tests.Integration;

/// <summary>CR-141: keep or start fresh. Real PostgreSQL and the real route engine; the simulator is the dispatcher, so nothing is sent to a real RCS.</summary>
[Collection("Database")]
public class Cr141StartupResetTests(DatabaseFixture fixture)
{
    private static readonly Dictionary<string, string?> ReceiveRule = new() { ["RouteEngine:RequireReceiveRequest"] = "true" };

    /// <summary>The cancel makes the PLC cycle write 0 / 0 to the stations in the background. Wait for it and remove what it wrote, so it cannot land in a later test (the PLC cycle tests count every write record).</summary>
    private static async Task CleanAsync(RoutingKit kit) { await Task.Delay(1500); await kit.H.Db(db => db.PlcWriteRecords.ExecuteDeleteAsync()); }

    [Fact]
    public async Task The_reset_cancels_open_orders_releases_what_they_hold_and_clears_the_stock_but_keeps_the_history()
    {
        await using var kit = await Cr073RackExchangeTests.ReadyKitAsync(fixture, ReceiveRule);
        await kit.H.StockAsync("A4", RackKind.Full, 1);
        var order = (await kit.StartAsync("reset-1", "A4", RequestType.PickupRequest, RackKind.Full, "PH2-05")).Order.Id;

        var state = await kit.H.Scoped(sp => sp.GetRequiredService<StartupResetService>().StateAsync());
        Assert.True(state.HasOldData); Assert.True(state.Counts.OpenOrders >= 1); Assert.True(state.Counts.Racks >= 1);

        var result = await kit.H.Scoped(sp => sp.GetRequiredService<StartupResetService>().ResetAsync("admin", StartupResetService.ConfirmText));

        Assert.False(result.After.HasOldData);
        Assert.Equal(0, result.After.Racks);
        Assert.Equal(OrderState.Cancelled, (await kit.OrderAsync(order)).State);   // the order stays as history
        Assert.Equal(0, await kit.H.Db(db => db.Reservations.CountAsync(r => r.Status == ReservationStatus.Active)));
        Assert.True(await kit.H.Db(db => db.TransportOrders.CountAsync()) >= 1);
        await CleanAsync(kit);
    }

    [Fact]
    public async Task Without_the_typed_confirmation_nothing_changes()
    {
        await using var kit = await Cr073RackExchangeTests.ReadyKitAsync(fixture, ReceiveRule);
        await kit.H.StockAsync("A4", RackKind.Full, 1);
        var before = await kit.H.Scoped(sp => sp.GetRequiredService<StartupResetService>().StateAsync());
        foreach (var wrong in new string?[] { null, "", "reset", "YES" })
        {
            var ex = await Assert.ThrowsAsync<AppException>(() => kit.H.Scoped(sp => sp.GetRequiredService<StartupResetService>().ResetAsync("admin", wrong)));
            Assert.Equal("STARTUP_RESET_NOT_CONFIRMED", ex.Code);
        }
        var after = await kit.H.Scoped(sp => sp.GetRequiredService<StartupResetService>().StateAsync());
        Assert.Equal(before.Counts, after.Counts);
        await CleanAsync(kit);
    }

    [Fact]
    public async Task Running_the_reset_twice_is_harmless()
    {
        await using var kit = await Cr073RackExchangeTests.ReadyKitAsync(fixture, ReceiveRule);
        await kit.H.StockAsync("A4", RackKind.Full, 1);
        await kit.StartAsync("reset-2", "A4", RequestType.PickupRequest, RackKind.Full, "PH2-05");
        await kit.H.Scoped(sp => sp.GetRequiredService<StartupResetService>().ResetAsync("admin", StartupResetService.ConfirmText));
        var second = await kit.H.Scoped(sp => sp.GetRequiredService<StartupResetService>().ResetAsync("admin", StartupResetService.ConfirmText));
        Assert.Equal(0, second.Before.OpenOrders); Assert.Equal(0, second.OrdersCancelled); Assert.False(second.After.HasOldData);
        await CleanAsync(kit);
    }
}
