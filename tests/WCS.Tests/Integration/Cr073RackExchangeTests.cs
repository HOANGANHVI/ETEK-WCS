using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using WCS.Application.Common;
using WCS.Application.Routing;
using WCS.Domain.Common;
using WCS.Domain.Locations;
using WCS.Domain.Plc;
using WCS.Domain.Routing;
using WCS.Infrastructure.Seeding;
using WCS.Tests.Support;

namespace WCS.Tests.Integration;

/// <summary>
/// CR-073: the direct rack exchange A3/A4 &lt;-&gt; D1/D2 (PH2-05 + PH2-06) and the renumbering of the later Phase 2 processes. Real PostgreSQL, real seeders and route engine,
/// SIMULATOR dispatcher; PLC ports and approvals are TEST data.
/// </summary>
[Collection("Database")]
public class Cr073RackExchangeTests(DatabaseFixture fixture)
{
    private Task<RoutingKit> ReadyKitAsync() => ReadyKitAsync(fixture);

    /// <summary>CR-121: shared with the one-way tests, which run with the receive rule of the deployment.</summary>
    internal static async Task<RoutingKit> ReadyKitAsync(DatabaseFixture fixture, IReadOnlyDictionary<string, string?>? config = null, Action<IServiceCollection>? more = null)
    {
        var kit = await RoutingKit.CreateAsync(fixture, seedPorts: false, more: more, extraConfig: config);
        await kit.H.Db(async db => { db.Locations.RemoveRange(await db.Locations.ToListAsync()); await db.SaveChangesAsync(); return 0; });
        await kit.With(sp => sp.GetRequiredService<WcsDataSeeder>().SeedDefaultLocationsAsync());
        await kit.With(sp => sp.GetRequiredService<DefaultProcessSeeder>().SeedAsync());
        await kit.H.Db(async db =>
        {   // TEST commissioning: one enabled PLC and one approved port for every location that needs PLC permission
            var now = kit.H.Clock.UtcNow;
            var plc = new PlcConnection("PLC-SIM", "PLC-SIM", "10.0.0.9", now);
            plc.Update("PLC-SIM", "10.0.0.9", null, null, null, null, null, null, null, null, null, true, "test", now);
            db.PlcConnections.Add(plc); await db.SaveChangesAsync();
            var order = 0;
            foreach (var l in await db.Locations.AsNoTracking().Where(x => x.RequiresPlcPermission).OrderBy(x => x.Code).ToListAsync())
            {
                var st = new PlcStation(l.Code, "PLC-SIM", ++order, now); st.Update(l.Code, true, now); db.PlcStations.Add(st); await db.SaveChangesAsync();
                var point = new StationIoPoint("PLC-SIM", l.Code, 1, "Handshake", "Request_Ack", PlcSignalDirection.SoftwareToPlc, PlcDataType.Bool, "M9101", "test", now);
                point.ConfigureAddress($"M{1000 + order}", null, null, now); point.Approve("engineer", now); db.StationIoPoints.Add(point);
            }
            await db.SaveChangesAsync();
            return 0;
        });
        foreach (var code in new[] { "PH2-05", "PH2-06" })
        {
            var (id, version) = await kit.H.Db(async db =>
            {
                var p = await db.BusinessProcesses.AsNoTracking().SingleAsync(x => x.Code == code);
                return (p.Id, (await db.BusinessProcessVersions.AsNoTracking().SingleAsync(v => v.ProcessId == p.Id && v.State == ProcessConfigState.Published)).Id);
            });
            await kit.With(sp => sp.GetRequiredService<ProcessAdminService>().SetQueueScopeAsync(id, "TEST-" + code, "test"));
            await kit.With(sp => sp.GetRequiredService<ProcessAdminService>().SetReadinessAsync(version, "Ready", "test evidence", "admin"));
        }
        return kit;
    }

    private static async Task<TransportOrder> FullAsync(RoutingKit kit, string at = "A3", string key = "full") =>
        await kit.OrderAsync((await kit.StartAsync(key, at, RequestType.PickupRequest, RackKind.Full, "PH2-05")).Order.Id);

    private static async Task<TransportOrder> EmptyAsync(RoutingKit kit, string at = "D1", string key = "empty") =>
        await kit.OrderAsync((await kit.StartAsync(key, at, RequestType.PickupRequest, RackKind.Empty, "PH2-06")).Order.Id);

    private static async Task StockAsync(RoutingKit kit) { await kit.H.StockAsync("A3", RackKind.Full, 1); await kit.H.StockAsync("D1", RackKind.Empty, 1); }

    [Fact]
    public async Task One_direction_alone_waits_and_both_directions_start_together_swap_the_racks_and_complete()
    {
        await using var kit = await ReadyKitAsync();
        await StockAsync(kit);
        var alone = await FullAsync(kit);
        Assert.Equal(OrderState.Waiting, alone.State); Assert.Equal(WaitKind.ExchangeNotReady, alone.WaitKind);
        Assert.StartsWith("EXCHANGE_NO_PARTNER", alone.StateReason); Assert.Empty(alone.Legs);
        Assert.Equal(0, await kit.H.Db(d => d.Reservations.CountAsync()));

        var other = await EmptyAsync(kit);
        var full = await kit.OrderAsync(alone.Id);
        Assert.NotNull(full.ExchangeId); Assert.Equal(full.ExchangeId, other.ExchangeId);
        var a = Assert.Single(full.Legs); var d = Assert.Single(other.Legs);
        Assert.Null(a.DestinationLocationCode); Assert.Null(d.DestinationLocationCode);   // no AMR is sent to a station that still holds a rack
        Assert.NotNull(a.AgvId); Assert.NotNull(d.AgvId); Assert.NotEqual(a.AgvId, d.AgvId);
        Assert.Equal(4, await kit.H.Db(db => db.Reservations.CountAsync(r => r.Status == ReservationStatus.Active)));   // two racks, two destinations

        // AMR 1 has picked and left, AMR 2 not yet: AMR 1 keeps its rack and gets no destination
        await kit.PickAsync(a.Id); await kit.ExitAsync(a.Id, "A3"); await kit.TickAsync();
        var holding = await kit.OrderAsync(full.Id);
        Assert.Null(holding.Legs.Single().DestinationLocationCode); Assert.StartsWith("EXCHANGE_WAIT_PARTNER", holding.StateReason);

        // AMR 2 has picked but still stands in D1: still no destination for AMR 1
        await kit.PickAsync(d.Id); await kit.TickAsync();
        Assert.Null((await kit.OrderAsync(full.Id)).Legs.Single().DestinationLocationCode);

        await kit.ExitAsync(d.Id, "D1"); await kit.TickAsync();
        Assert.Equal("D1", (await kit.OrderAsync(full.Id)).Legs.Single().DestinationLocationCode);
        Assert.Equal("A3", (await kit.OrderAsync(other.Id)).Legs.Single().DestinationLocationCode);
        Assert.Null(await kit.RackAtAsync("D1"));   // nothing is moved in the inventory before the drop is confirmed

        await kit.DropAsync(a.Id); await kit.DropAsync(d.Id); await kit.ExitAsync(a.Id, "D1"); await kit.ExitAsync(d.Id, "A3"); await kit.TickAsync();
        Assert.Equal(OrderState.Completed, (await kit.OrderAsync(full.Id)).State);
        Assert.Equal(OrderState.Completed, (await kit.OrderAsync(other.Id)).State);
        Assert.Equal(RackStatus.Full, (await kit.RackAtAsync("D1"))!.Status);
        Assert.Equal(RackStatus.Empty, (await kit.RackAtAsync("A3"))!.Status);
        Assert.Equal(0, await kit.H.Db(db => db.Reservations.CountAsync(r => r.Status == ReservationStatus.Active)));
    }

    [Fact]
    public async Task With_only_one_AGV_both_directions_wait_and_nothing_is_reserved_until_the_second_one_is_there()
    {
        await using var kit = await ReadyKitAsync();
        await StockAsync(kit);
        await SetAgvAsync(kit, "AGV2", false);
        var full = await FullAsync(kit); var empty = await EmptyAsync(kit);
        await kit.TickAsync();
        foreach (var o in new[] { await kit.OrderAsync(full.Id), await kit.OrderAsync(empty.Id) })
        { Assert.Equal(OrderState.Waiting, o.State); Assert.Empty(o.Legs); Assert.Null(o.ExchangeId); Assert.Contains("AGV", o.StateReason); }
        Assert.Equal(0, await kit.H.Db(d => d.Reservations.CountAsync()));

        await SetAgvAsync(kit, "AGV2", true);
        await kit.TickAsync();
        Assert.Single((await kit.OrderAsync(full.Id)).Legs); Assert.Single((await kit.OrderAsync(empty.Id)).Legs);
    }

    private static Task SetAgvAsync(RoutingKit kit, string code, bool enabled) => kit.H.Db(async db =>
    {
        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE agvs SET \"Enabled\" = {enabled} WHERE \"Code\" = {code}");
        return 0;
    });

    [Fact]
    public async Task A_second_pair_waits_until_the_running_exchange_is_finished()
    {
        await using var kit = await ReadyKitAsync();
        await StockAsync(kit); await kit.H.StockAsync("A4", RackKind.Full, 1); await kit.H.StockAsync("D2", RackKind.Empty, 1);
        await FullAsync(kit); await EmptyAsync(kit);
        var third = await FullAsync(kit, "A4", "full-2"); var fourth = await EmptyAsync(kit, "D2", "empty-2");
        await kit.TickAsync();
        foreach (var o in new[] { await kit.OrderAsync(third.Id), await kit.OrderAsync(fourth.Id) })
        { Assert.Empty(o.Legs); Assert.StartsWith("EXCHANGE_BUSY", o.StateReason); }
    }

    [Fact]
    public async Task A_failed_pick_leaves_the_other_AMR_holding_its_rack_and_the_exchange_goes_on_once_the_pick_is_confirmed()
    {
        await using var kit = await ReadyKitAsync();
        await StockAsync(kit);
        var full = await FullAsync(kit); var empty = await EmptyAsync(kit);
        full = await kit.OrderAsync(full.Id);
        var a = full.Legs.Single(); var d = empty.Legs.Single();
        await kit.PickAsync(a.Id); await kit.ExitAsync(a.Id, "A3");
        await kit.Run(sp => sp.GetRequiredService<IRouteEngine>().ReportLegProblemAsync(d.Id, "LEG_RCS_INTERRUPTED", "PICK_FAILED"));
        await kit.TickAsync();
        var held = await kit.OrderAsync(full.Id);
        Assert.Equal(OrderState.Waiting, held.State); Assert.StartsWith("EXCHANGE_PARTNER_PROBLEM", held.StateReason);
        Assert.Equal(WaitKind.DestinationUnavailable_AgvHoldingRack, held.Legs.Single().WaitKind); Assert.Null(held.Legs.Single().DestinationLocationCode);
        Assert.NotNull(await kit.RackAtAsync("D1"));   // the rack that was not picked stays where it is
        Assert.Contains(await kit.H.Db(db => db.RoutingEvents.Select(e => e.Kind).ToListAsync()), k => k == "EXCHANGE_PARTNER_PROBLEM");
        // neither direction can be cancelled blindly
        var refused = await Assert.ThrowsAsync<AppException>(() => kit.With(sp => sp.GetRequiredService<IRouteEngine>().CancelAsync(empty.Id, "test", "admin")));
        Assert.Equal("ORDER_NOT_CANCELLABLE", refused.Code);

        await kit.PickAsync(d.Id); await kit.ExitAsync(d.Id, "D1"); await kit.TickAsync();   // the Admin resolved the pick
        Assert.Equal("D1", (await kit.OrderAsync(full.Id)).Legs.Single().DestinationLocationCode);
    }

    /// <summary>TEST stand-in of the RCS API: records every cancelTask and accepts it. Nothing else is called by the cancel.</summary>
    private sealed class CancelRecorder : WCS.Application.Abstractions.IRcsClient
    {
        public List<string> Cancelled { get; } = [];
        public Task<WCS.Application.Abstractions.RcsCallResult> CancelTaskAsync(string requestCode, string? rcsTaskCode, CancellationToken ct = default)
        { lock (Cancelled) Cancelled.Add(requestCode); return Task.FromResult(new WCS.Application.Abstractions.RcsCallResult(WCS.Application.Abstractions.RcsCallOutcome.Accepted, rcsTaskCode, null)); }
        public Task<WCS.Application.Abstractions.RcsCallResult> CreateTaskAsync(WCS.Application.Abstractions.RcsCreateTaskRequest request, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<WCS.Application.Abstractions.RcsCallResult> ContinueTaskAsync(string requestCode, string? rcsTaskCode, string destinationLocationCode, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<(WCS.Application.Abstractions.RcsTaskStatus Status, string? RcsTaskCode)> QueryTaskStatusAsync(string requestCode, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<WCS.Application.Abstractions.RcsAgvStatus?> QueryAgvStatusAsync(string robotCode, CancellationToken ct = default) => throw new NotSupportedException();
    }

    [Fact]
    public async Task CR124_cancelling_an_exchange_sends_cancelTask_for_both_tasks_and_cancels_both_directions()
    {
        var rcs = new CancelRecorder();
        await using var kit = await ReadyKitAsync(fixture, more: s => s.AddSingleton<WCS.Application.Abstractions.IRcsClient>(rcs));
        await StockAsync(kit);
        var alone = await FullAsync(kit);
        var other = await EmptyAsync(kit);
        var full = await kit.OrderAsync(alone.Id);
        Assert.All(full.Legs.Concat(other.Legs), l => Assert.NotNull(l.AgvTaskCode));
        await kit.H.Db(db => db.Database.ExecuteSqlRawAsync("UPDATE transport_orders SET \"ExecutionMode\" = 'Real'"));   // TEST: the orders stand for orders of the real RCS
        var dto = await kit.With(sp => sp.GetRequiredService<RcsPlanHandshake>().CancelOrderAsync(other.Id, "test", "admin"));
        Assert.Equal("Cancelled", dto.State);
        Assert.Equal(OrderState.Cancelled, (await kit.OrderAsync(full.Id)).State);                         // both directions together
        Assert.Equal(full.Legs.Concat(other.Legs).Select(l => l.AgvRequestCode).Order(), rcs.Cancelled.Order());   // one cancelTask per task
        Assert.Equal(0, await kit.H.Db(db => db.Reservations.CountAsync(r => r.Status == ReservationStatus.Active)));
        Assert.NotNull(await kit.RackAtAsync("A3")); Assert.NotNull(await kit.RackAtAsync("D1"));      // nothing moved
    }

    [Fact]
    public async Task The_migration_renumbers_the_default_processes_and_keeps_their_ids_orders_and_history()
    {
        await using var h = await Harness.CreateAsync(fixture);
        await h.RunAsync(async sp =>
        {
            var db = sp.GetRequiredService<WCS.Infrastructure.Persistence.WcsDbContext>();
            var migrator = db.GetInfrastructure().GetRequiredService<IMigrator>();
            await migrator.MigrateAsync("20261128082316_AddRcsMapPoints");
            var old = new (string Code, string Type, string Kind)[]
            {
                ("PH2-04", "DeliveryRequest", "Full"), ("PH2-05", "ManualRequest", "Empty"), ("PH2-06", "ManualRequest", "Full"), ("PH2-07", "PickupRequest", "Full"), ("PH2-08", "DeliveryRequest", "Empty"),
                ("PH2-09", "PickupRequest", "Empty"), ("PH2-10", "DeliveryRequest", "Full"), ("PH2-11", "PickupRequest", "Full"), ("PH2-12", "PickupRequest", "Empty"),
            };
            var ids = old.ToDictionary(o => o.Code, _ => Guid.NewGuid());
            foreach (var o in old)
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO business_processes ("Id","Code","Name","RequestType","RackKind","TriggerLocationCodesCsv","ReviewBlocked","Enabled","CreatedAt","UpdatedAt","RequiresReadiness")
                    VALUES ({ids[o.Code]},{o.Code},{"name of " + o.Code},{o.Type},{o.Kind},'X1',false,true,now(),now(),true)
                    """);
            await migrator.MigrateAsync();
            var after = await db.BusinessProcesses.AsNoTracking().ToDictionaryAsync(p => p.Id, p => (p.Code, p.Name));
            foreach (var (was, now) in new[] { ("PH2-04", "PH2-04"), ("PH2-05", "PH2-07"), ("PH2-06", "PH2-08"), ("PH2-07", "PH2-09"), ("PH2-08", "PH2-10"), ("PH2-09", "PH2-11"), ("PH2-10", "PH2-12"), ("PH2-11", "PH2-13"), ("PH2-12", "PH2-14") })
                Assert.Equal((now, "name of " + was), after[ids[was]]);
            Assert.Equal(8, await db.AuditLog.CountAsync(a => a.Action == "PROCESS_RENUMBER"));
        });
    }
}
