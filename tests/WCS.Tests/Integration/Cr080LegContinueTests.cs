using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using WCS.Application.Abstractions;
using WCS.Application.RcsIntegration;
using WCS.Domain.Common;
using WCS.Domain.Rcs;
using WCS.Domain.Routing;
using WCS.Tests.Support;
using Xunit;
using static WCS.Tests.Support.RoutingKit;

namespace WCS.Tests.Integration;

/// <summary>CR-080: the continueTask outbox of a routing LEG (the persistence rules only; no RCS is contacted).</summary>
[Collection("Database")]
public sealed class Cr080LegContinueTests(DatabaseFixture fixture)
{
    [Fact]
    public async Task A_rejected_continue_of_a_leg_is_recorded_on_the_leg_which_keeps_everything_and_nothing_is_due_again()
    {
        await using var kit = await RoutingKit.CreateAsync(fixture);
        var (_, deliver) = await kit.CreateProcessAsync("T-DROP", RequestType.DeliveryRequest, RackKind.Empty, ["A2"],
            new("s1", [Move("s1", 1, "Delivery", "Candidates", "Request", "done", [Src(1, "B2")]), Done()]));
        await kit.PublishAsync(deliver);
        await kit.H.StockAsync("B2", RackKind.Empty, 1);
        var order = await kit.OrderAsync((await kit.StartAsync("leg80", "A2", RequestType.DeliveryRequest, RackKind.Empty, "T-DROP")).Order.Id);
        var leg = order.Legs.Single();
        Task<T> Use<T>(Func<RcsIntegrationService, Task<T>> f) => kit.With(sp => f(sp.GetRequiredService<RcsIntegrationService>()));
        var reservations = await kit.H.Db(d => d.Reservations.CountAsync(r => r.ClosedAt == null));

        await Use(async s => { await s.BeginCreateAsync(leg.AgvRequestCode, "req-create", "T1", null); await s.RecordCreateAsync(leg.AgvRequestCode, RcsCallOutcome.Accepted, "RCS-LEG-1"); return 0; });
        await kit.With(async sp =>
        {
            var s = sp.GetRequiredService<RcsIntegrationService>();
            await sp.GetRequiredService<IUnitOfWork>().ExecuteAsync(async t => { await s.EnqueueContinueAsync(leg.AgvRequestCode, "A2", t); await s.EnqueueContinueAsync(leg.AgvRequestCode, "A2", t); return 0; });
            return 0;
        });
        Assert.Equal(1, await kit.H.Db(d => d.RcsContinueRequests.CountAsync()));
        kit.H.Clock.Advance(TimeSpan.FromSeconds(5));
        Assert.Single(await Use(s => s.DueLegContinuesAsync(TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(15))));

        var claim = await Use(s => s.ClaimContinueAsync(leg.AgvRequestCode, "A2", "req-continue"));
        Assert.True(claim.Send); Assert.Equal("RCS-LEG-1", claim.Request!.RcsTaskId);
        await Use(async s => { await s.RecordContinueAsync(claim.Request.Id, RcsContinueState.Rejected, "1", "not now", 200); return 0; });

        kit.H.Clock.Advance(TimeSpan.FromHours(1));
        Assert.Empty(await Use(s => s.DueLegContinuesAsync(TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(15))));
        Assert.False((await Use(s => s.ClaimContinueAsync(leg.AgvRequestCode, "A2", "other"))).Send);
        var after = (await kit.OrderAsync(order.Id)).Legs.Single();
        Assert.Equal(leg.State, after.State);
        Assert.Equal(reservations, await kit.H.Db(d => d.Reservations.CountAsync(r => r.ClosedAt == null)));
        Assert.Equal(1, await kit.H.Db(d => d.RoutingEvents.CountAsync(e => e.LegId == leg.Id && e.Kind == "LEG_CONTINUE_REJECTED")));
    }
}
