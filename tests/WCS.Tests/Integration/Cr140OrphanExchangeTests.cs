using WCS.Application.Routing;
using WCS.Domain.Common;
using WCS.Domain.Routing;
using WCS.Tests.Support;

namespace WCS.Tests.Integration;

/// <summary>
/// CR-140 part A: an exchange order (CR-073) that waits for its partner and has no leg yet may be withdrawn when its station stops asking (as every other waiting order, CR-108).
/// A started exchange (both legs exist) is never withdrawn one direction alone. Real PostgreSQL, real route engine, the receive rule on.
/// </summary>
[Collection("Database")]
public class Cr140OrphanExchangeTests(DatabaseFixture fixture)
{
    private static readonly Dictionary<string, string?> ReceiveRule = new() { ["RouteEngine:RequireReceiveRequest"] = "true" };

    private static async Task<TransportOrder> StartAsync(RoutingKit kit, string key, string at, RackKind kind, string process) =>
        await kit.OrderAsync((await kit.StartAsync(key, at, RequestType.PickupRequest, kind, process)).Order.Id);

    [Fact]
    public async Task An_exchange_order_that_waits_alone_with_no_leg_may_be_withdrawn()
    {
        await using var kit = await Cr073RackExchangeTests.ReadyKitAsync(fixture, ReceiveRule);
        await kit.H.StockAsync("A4", RackKind.Full, 1);
        var alone = await StartAsync(kit, "alone", "A4", RackKind.Full, "PH2-05");
        Assert.Equal(OrderState.Waiting, alone.State); Assert.Empty(alone.Legs); Assert.NotNull(alone.ExchangeGroup);
        Assert.True(RouteEngine.MayWithdrawWhileWaiting(alone));
    }

    [Fact]
    public async Task A_started_exchange_is_never_withdrawn_one_direction_alone()
    {
        await using var kit = await Cr073RackExchangeTests.ReadyKitAsync(fixture, ReceiveRule);
        await kit.H.StockAsync("A4", RackKind.Full, 1); await kit.H.StockAsync("D2", RackKind.Empty, 1);
        var full = await StartAsync(kit, "full", "A4", RackKind.Full, "PH2-05");
        var empty = await StartAsync(kit, "empty", "D2", RackKind.Empty, "PH2-06");
        full = await kit.OrderAsync(full.Id); empty = await kit.OrderAsync(empty.Id);
        Assert.NotNull(full.ExchangeId); Assert.NotEmpty(full.Legs); Assert.NotEmpty(empty.Legs);
        Assert.False(RouteEngine.MayWithdrawWhileWaiting(full));
        Assert.False(RouteEngine.MayWithdrawWhileWaiting(empty));
    }
}
