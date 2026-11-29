using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using WCS.Application.Abstractions;
using WCS.Application.Common;
using WCS.Application.Config;
using WCS.Application.Routing;
using WCS.Application.Services;
using WCS.Domain.Common;
using WCS.Domain.Locations;
using WCS.Domain.Routing;
using WCS.Tests.Support;
using static WCS.Tests.Support.RoutingKit;

namespace WCS.Tests.Integration;

/// <summary>CR-057: a location is removed only when nothing depends on it any more; past records keep showing it.</summary>
[Collection("Database")]
public class Cr057LocationRemovalTests(DatabaseFixture fixture)
{
    private static Task<T> Config<T>(RoutingKit kit, Func<OperationalConfigService, Task<T>> call) => kit.With(sp => call(sp.GetRequiredService<OperationalConfigService>()));
    private static Task NewAsync(RoutingKit kit, string code) =>
        Config(kit, s => s.SaveLocationAsync(new SaveLocationCommand(code, "QA " + code, LocationType.Buffer, 2, AllowedRackKind.Any, true, false), true));
    private static async Task<string[]> BlockersAsync(RoutingKit kit, string code) => [.. (await Config(kit, s => s.RemovalAsync(code))).Blockers.Select(b => b.Code)];
    private static async Task<string> RefusedAsync(RoutingKit kit, string code, string? reason = "x", string? confirm = null) =>
        (await Assert.ThrowsAsync<AppException>(() => Config(kit, s => s.DeleteLocationAsync(code, reason, confirm ?? code)))).Code;
    private static Task<bool> ExistsAsync(RoutingKit kit, string code) => kit.H.Db(d => d.Locations.AnyAsync(l => l.Code == code && l.RemovedAt == null));

    [Fact]
    public async Task A_location_nothing_depends_on_is_deleted_after_the_code_and_a_reason()
    {
        await using var kit = await RoutingKit.CreateAsync(fixture);
        await NewAsync(kit, "Q9");
        var plan = await Config(kit, s => s.RemovalAsync("Q9"));
        Assert.True(plan.CanDelete);
        Assert.Empty(plan.Blockers);
        Assert.Equal("REASON_REQUIRED", await RefusedAsync(kit, "Q9", " "));
        Assert.Equal("LOCATION_CODE_CONFIRMATION", await RefusedAsync(kit, "Q9", "x", "Q8"));
        Assert.True(await ExistsAsync(kit, "Q9"));
        Assert.Equal("Q9", await Config(kit, s => s.DeleteLocationAsync("Q9", "entered by mistake", "q9")));
        Assert.False(await ExistsAsync(kit, "Q9"));
        var removed = await kit.H.Db(d => d.Locations.SingleAsync(l => l.Code == "Q9"));            // the row stays, marked
        Assert.False(removed.Enabled);
        Assert.Contains(await kit.With(sp => sp.GetRequiredService<WcsQueries>().ListRemovedLocationsAsync()), r => r.Id == removed.Id && r.Code == "Q9");
        Assert.DoesNotContain(await kit.With(sp => sp.GetRequiredService<WcsQueries>().ListLocationsAsync()), l => l.Code == "Q9");
        await Assert.ThrowsAsync<AppException>(() => Config(kit, s => s.RemovalAsync("Q9")));       // not found any more
        await NewAsync(kit, "Q9");                                                                  // the code is free again
        Assert.True(await ExistsAsync(kit, "Q9"));
        Assert.Equal(2, await kit.H.Db(d => d.Locations.CountAsync(l => l.Code == "Q9")));
    }

    [Fact]
    public async Task Racks_a_process_definition_and_unfinished_work_each_keep_a_location()
    {
        await using var kit = await RoutingKit.CreateAsync(fixture);
        await NewAsync(kit, "Q1"); await NewAsync(kit, "Q2");
        await kit.H.StockAsync("Q1", RackKind.Full, 1);
        Assert.Equal(["LOCATION_DELETE_RACKS"], await BlockersAsync(kit, "Q1"));                    // the stock declaration is a finished record
        Assert.Equal("LOCATION_DELETE_RACKS", await RefusedAsync(kit, "Q1"));
        var (_, v) = await kit.CreateProcessAsync("T-LOC", RequestType.PickupRequest, RackKind.Full, ["Q1"], OneLeg("Request", Dest(1, "Q2")));
        var named = (await Config(kit, s => s.RemovalAsync("Q2"))).Blockers.Single();
        Assert.Equal(("LOCATION_DELETE_PROCESS", "T-LOC v1"), (named.Code, named.Detail));                  // a draft counts as well
        Assert.Contains("LOCATION_DELETE_PROCESS", await BlockersAsync(kit, "Q1"));                     // as a trigger location
        await kit.PublishAsync(v);
        var order = (await kit.StartAsync("R-1", "Q1", RequestType.PickupRequest, RackKind.Full)).Order.Id;
        await kit.TickAsync();
        var leg = (await kit.OrderAsync(order)).Legs.Single();
        Assert.Contains("LOCATION_DELETE_OPEN_WORK", await BlockersAsync(kit, "Q2"));                  // an order is on its way there
        await kit.PickAsync(leg.Id); await kit.DropAsync(leg.Id);
        await kit.TickAsync();
        Assert.Equal(["LOCATION_DELETE_PROCESS"], await BlockersAsync(kit, "Q1"));                      // finished: only the definition still names it
        Assert.True(await ExistsAsync(kit, "Q1"));
    }

    [Fact]
    public async Task A_replaced_version_keeps_a_location_only_while_an_order_still_follows_it()
    {
        await using var kit = await RoutingKit.CreateAsync(fixture);                                   // CR-059
        await NewAsync(kit, "Q1"); await NewAsync(kit, "Q2"); await NewAsync(kit, "Q3");
        await kit.H.StockAsync("Q1", RackKind.Full, 1);
        var (process, v1) = await kit.CreateProcessAsync("T-VER", RequestType.PickupRequest, RackKind.Full, ["Q1"], OneLeg("Request", Dest(1, "Q2")));
        await kit.PublishAsync(v1);
        var order = (await kit.StartAsync("R-1", "Q1", RequestType.PickupRequest, RackKind.Full)).Order.Id;
        await kit.TickAsync();
        var v2 = (await kit.With(sp => sp.GetRequiredService<ProcessAdminService>().NewVersionAsync(process, v1, "test"))).Id;
        await kit.With(sp => sp.GetRequiredService<ProcessAdminService>().SaveDefinitionAsync(v2, OneLeg("Request", Dest(1, "Q3"))));
        async Task<string?> UsedByAsync(string code) => (await Config(kit, s => s.RemovalAsync(code))).Blockers.SingleOrDefault(b => b.Code == "LOCATION_DELETE_PROCESS")?.Detail;
        Assert.Equal("T-VER v2", await UsedByAsync("Q3"));                                              // a draft counts
        await kit.PublishAsync(v2);                                                                      // version 1 is replaced
        Assert.Equal("T-VER v1", await UsedByAsync("Q2"));                                              // the running order still follows it
        var leg = (await kit.OrderAsync(order)).Legs.Single();
        await kit.PickAsync(leg.Id); await kit.DropAsync(leg.Id); await kit.TickAsync();
        Assert.True((await kit.OrderAsync(order)).IsTerminal);
        Assert.Null(await UsedByAsync("Q2"));
        Assert.Equal("T-VER v2", await UsedByAsync("Q3"));
    }

    [Fact]
    public async Task A_location_named_by_the_deployment_configuration_is_removed_after_a_warning()
    {
        await using var kit = await RoutingKit.CreateAsync(fixture);
        var plan = await Config(kit, s => s.RemovalAsync("F5"));                                       // CR-058
        Assert.True(plan.CanDelete, string.Join(",", plan.Blockers.Select(b => b.Code)));
        Assert.Equal([("LOCATION_WARN_FLOW_STATION", "BP-05, BP-06"), ("LOCATION_WARN_FLOW_DESTINATION", "BP-01")], plan.Warnings.Select(w => (w.Code, w.Detail)));
        await Config(kit, s => s.DeleteLocationAsync("F5", "not used on this site", "F5"));
        Assert.False(await ExistsAsync(kit, "F5"));
        Assert.Contains("F5", await kit.With(sp => sp.GetRequiredService<WcsQueries>().RemovedOnlyCodesAsync()));
        var refused = await Assert.ThrowsAsync<AppException>(() => kit.With(sp => sp.GetRequiredService<ITaskOrchestrator>().CreateTaskAsync(new CreateTaskCommand("R-F5", "BP05", "F5", null))));
        Assert.Equal("STATION_NOT_FOUND", refused.Code);
        await NewAsync(kit, "F5");
        Assert.DoesNotContain("F5", await kit.With(sp => sp.GetRequiredService<WcsQueries>().RemovedOnlyCodesAsync()));
    }

    [Fact]
    public async Task A_linked_port_and_protected_stations_keep_a_location()
    {
        await using var kit = await RoutingKit.CreateAsync(fixture, extraConfig: new Dictionary<string, string?> { ["RouteEngine:ProtectedLocationCodes:0"] = "A3" });   // CR-073: the default list is empty
        var a1 = await BlockersAsync(kit, "A1");
        Assert.Contains("LOCATION_DELETE_PORT", a1);
        await NewAsync(kit, "A3");
        Assert.Contains("LOCATION_DELETE_PROTECTED", await BlockersAsync(kit, "A3"));
        Assert.Equal("LOCATION_DELETE_PROTECTED", await RefusedAsync(kit, "A3"));
        await Assert.ThrowsAsync<AppException>(() => Config(kit, s => s.RemovalAsync("NOPE")));
    }
}
