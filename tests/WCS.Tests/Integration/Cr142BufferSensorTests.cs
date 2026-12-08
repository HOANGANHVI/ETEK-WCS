using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using WCS.Application.Plc;
using WCS.Domain.Common;
using WCS.Domain.Inventory;
using WCS.Domain.Locations;
using WCS.Domain.Plc;
using WCS.Domain.Users;
using WCS.Infrastructure.Persistence;
using WCS.Infrastructure.Plc;
using WCS.Tests.Support;

namespace WCS.Tests.Integration;

/// <summary>CR-142: the rack sensor of a Buffer is compared with the stock; it never changes the stock and never writes a PLC.</summary>
public class Cr142BufferRuleTests
{
    [Theory]
    [InlineData(0, false, false, BufferCheck.Match)]
    [InlineData(1, false, true, BufferCheck.Match)]
    [InlineData(1, false, false, BufferCheck.Mismatch)]   // the rack was taken away by hand
    [InlineData(0, false, true, BufferCheck.Mismatch)]    // a rack nobody booked
    [InlineData(1, true, false, BufferCheck.Skipped)]     // an order is moving a rack there: the sensor is expected to change
    [InlineData(0, true, true, BufferCheck.Skipped)]
    [InlineData(1, false, null, BufferCheck.Unknown)]     // no link: neither 0 nor 1
    [InlineData(0, true, null, BufferCheck.Unknown)]
    public void The_stock_decides_and_the_sensor_only_confirms_or_contradicts(int racks, bool busy, bool? sensor, BufferCheck expected) =>
        Assert.Equal(expected, BufferReconcile.Evaluate(racks, busy, sensor));

    [Fact]
    public void The_starting_addresses_are_the_ones_of_the_project_owner() =>
        Assert.Equal(new[] { "M9323", "M9322", "M9321", "M9320" }, new[] { "P1", "P2", "P3", "P4" }.Select(c => BufferSensorService.DefaultAddresses[c]));
}

[Collection("Database")]
public class Cr142BufferSensorTests(DatabaseFixture fixture)
{
    private async Task<(Harness H, Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> F, HttpClient Admin)> ArrangeAsync(string clearStableSeconds = "0")
    {
        var h = await Harness.CreateAsync(fixture);
        var seed = new DbApiFactory(fixture);
        using (var scope = seed.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<WcsDbContext>();
            db.Users.Add(TestUsers.Make("admin1", UserRole.Admin)); db.Users.Add(TestUsers.Make("op1", UserRole.Operator));
            await db.SaveChangesAsync();
            await scope.ServiceProvider.GetRequiredService<PlcCatalogSeeder>().SeedAsync();
        }
        await seed.DisposeAsync();
        await h.Db(async db =>
        {
            db.Locations.Add(new Location("A1", "A1", LocationType.Station, 1, AllowedRackKind.Any, true, h.Clock.UtcNow));
            foreach (var c in new[] { "P1", "P2" }) db.Locations.Add(new Location(c, c, LocationType.Buffer, 1, AllowedRackKind.Any, false, h.Clock.UtcNow));
            await db.SaveChangesAsync();
            return 0;
        });
        var cfg = new Dictionary<string, string?> { ["Plc:SimulatorPollingIntervalMs"] = "40", ["BufferSensor:StableSeconds"] = "0", ["BufferSensor:ClearStableSeconds"] = clearStableSeconds };   // CR-147
        var f = new DbApiFactory(fixture).WithWebHostBuilder(b => b.ConfigureAppConfiguration((_, c) => c.AddInMemoryCollection(cfg)));
        await f.Services.GetRequiredService<IPlcRuntime>().StartAsync();
        var admin = f.CreateClient().WithClientHeader();
        Assert.Equal(200, await admin.LoginAsync("admin1"));
        return (h, f, admin);
    }

    private static async Task<bool> WaitFor(Func<Task<bool>> cond, int ms = 6000)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < ms) { if (await cond()) return true; await Task.Delay(40); }
        return await cond();
    }

    private static Task<(int Status, System.Text.Json.JsonElement Root, string Raw)> Put(HttpClient c, string code, string? plc, string? address, bool enabled) =>
        c.SendJsonAsync(HttpMethod.Put, $"/api/buffers/sensors/{code}", new { plcId = plc, address, enabled });

    private static Task<int> Simulate(HttpClient c, string code, string plc, bool occupied) =>
        c.SendJsonAsync(HttpMethod.Post, $"/api/buffers/sensors/{code}/simulate", new { plcId = plc, occupied }).ContinueWith(t => t.Result.Status);

    private static async Task<bool?> SensorOf(HttpClient c, string code)
    {
        var r = await c.SendJsonAsync(HttpMethod.Get, "/api/buffers/sensors");
        var v = r.Root.GetProperty("data").EnumerateArray().First(x => x.GetProperty("locationCode").GetString() == code).GetProperty("sensorOccupied");
        return v.ValueKind == System.Text.Json.JsonValueKind.Null ? null : v.GetBoolean();
    }

    [Fact]
    public async Task Only_a_buffer_with_a_valid_free_bit_can_be_set_up_and_only_by_an_admin()
    {
        var (h, f, admin) = await ArrangeAsync();
        await using var _ = f;
        Assert.Equal("BUFFER_SENSOR_NOT_A_BUFFER", (await Put(admin, "A1", "PLC-02", "M9323", true)).Root.ErrorCode());
        Assert.Equal("BUFFER_SENSOR_ADDRESS", (await Put(admin, "P1", "PLC-02", "D100", true)).Root.ErrorCode());      // a word device is not a bit
        Assert.Equal("BUFFER_SENSOR_INCOMPLETE", (await Put(admin, "P1", null, "M9323", true)).Root.ErrorCode());     // on without a PLC
        Assert.Equal(200, (await Put(admin, "P1", "PLC-02", "M9323", true)).Status);
        Assert.Equal("BUFFER_SENSOR_ADDRESS_IN_USE", (await Put(admin, "P2", "PLC-02", "M9323", true)).Root.ErrorCode());   // two buffers, one bit
        Assert.Equal(200, (await Put(admin, "P2", "PLC-03", "M9323", true)).Status);                                         // another PLC has its own memory
        var op = f.CreateClient().WithClientHeader();
        Assert.Equal(200, await op.LoginAsync("op1"));
        Assert.Equal(403, (await Put(op, "P1", "PLC-02", "M9322", true)).Status);
        var seen = (await op.SendJsonAsync(HttpMethod.Get, "/api/buffers/sensors")).Root.GetProperty("data").EnumerateArray().First(x => x.GetProperty("locationCode").GetString() == "P1");
        Assert.Equal(System.Text.Json.JsonValueKind.Null, seen.GetProperty("plcId").ValueKind);   // an Operator does not see the PLC or the address
        Assert.Equal(System.Text.Json.JsonValueKind.Null, seen.GetProperty("address").ValueKind);
    }

    [Fact]
    public async Task A_lasting_difference_is_recorded_once_blocks_the_buffer_and_never_changes_the_stock()
    {
        var (h, f, admin) = await ArrangeAsync();
        await using var _ = f;
        await h.StockAsync("P1", RackKind.Full, 1);
        Assert.Equal(200, (await Put(admin, "P1", "PLC-02", "M9323", true)).Status);
        Assert.Equal(200, await Simulate(admin, "P1", "PLC-02", false));          // the stock says a rack is there, the sensor says no (taken away by hand)
        Assert.True(await WaitFor(async () => await SensorOf(admin, "P1") == false));

        var svc = f.Services;
        Assert.Equal(1, await svc.RunAsync(s => s.EvaluateAsync()));
        Assert.Equal(0, await svc.RunAsync(s => s.EvaluateAsync()));              // one open request per buffer: no duplicate
        var mism = await h.Db(db => db.BufferMismatches.ToListAsync());
        var m = Assert.Single(mism);
        Assert.True(m.InventoryOccupied); Assert.False(m.SensorOccupied); Assert.Equal(BufferMismatchStatus.Open, m.Status);
        Assert.True(await h.Db(db => db.Locations.Where(l => l.Code == "P1").Select(l => l.ReconciliationRequired).SingleAsync()));   // nobody is sent there until an Admin decides
        Assert.Equal(1, await h.Db(db => db.Racks.CountAsync()));                 // the stock is untouched

        // still different: the request cannot be closed
        Assert.Equal("BUFFER_MISMATCH_STILL_OPEN", (await admin.SendJsonAsync(HttpMethod.Post, $"/api/buffers/mismatches/{m.Id}/resolve", new { note = "x" })).Root.ErrorCode());
        // the rack is put back: it can be closed, the buffer is released, the history stays
        Assert.Equal(200, await Simulate(admin, "P1", "PLC-02", true));
        Assert.True(await WaitFor(async () => await SensorOf(admin, "P1") == true));
        Assert.Equal(200, (await admin.SendJsonAsync(HttpMethod.Post, $"/api/buffers/mismatches/{m.Id}/resolve", new { note = "rack put back" })).Status);
        Assert.False(await h.Db(db => db.Locations.Where(l => l.Code == "P1").Select(l => l.ReconciliationRequired).SingleAsync()));
        var kept = await h.Db(db => db.BufferMismatches.SingleAsync());
        Assert.Equal(BufferMismatchStatus.Resolved, kept.Status); Assert.Equal("admin1", kept.ResolvedBy);
    }

    [Fact]
    public async Task A_rack_that_nobody_booked_is_also_a_difference_and_a_match_records_nothing()
    {
        var (h, f, admin) = await ArrangeAsync();
        await using var _ = f;
        Assert.Equal(200, (await Put(admin, "P2", "PLC-02", "M9322", true)).Status);
        Assert.Equal(200, await Simulate(admin, "P2", "PLC-02", false));
        Assert.True(await WaitFor(async () => await SensorOf(admin, "P2") == false));
        Assert.Equal(0, await f.Services.RunAsync(s => s.EvaluateAsync()));      // empty and no rack: they agree
        Assert.Equal(200, await Simulate(admin, "P2", "PLC-02", true));
        Assert.True(await WaitFor(async () => await SensorOf(admin, "P2") == true));
        Assert.Equal(1, await f.Services.RunAsync(s => s.EvaluateAsync()));      // a rack that WCS does not know
        Assert.False((await h.Db(db => db.BufferMismatches.SingleAsync())).InventoryOccupied);
    }

    [Fact]
    public async Task While_the_plc_is_unreachable_the_sensor_is_unknown_and_nothing_is_recorded()
    {
        var (h, f, admin) = await ArrangeAsync();
        await using var _ = f;
        await h.StockAsync("P1", RackKind.Full, 1);
        Assert.Equal(200, (await Put(admin, "P1", "PLC-02", "M9323", true)).Status);
        Assert.Equal(200, await Simulate(admin, "P1", "PLC-02", true));
        Assert.True(await WaitFor(async () => await SensorOf(admin, "P1") == true));
        Assert.Equal(200, (await admin.SendJsonAsync(HttpMethod.Post, "/api/plc/simulator/plc-online", new { plcId = "PLC-02", online = false })).Status);
        Assert.True(await WaitFor(async () => await SensorOf(admin, "P1") is null));   // unknown, not 0
        Assert.Equal(0, await f.Services.RunAsync(s => s.EvaluateAsync()));
        Assert.Equal(0, await h.Db(db => db.BufferMismatches.CountAsync()));
        Assert.False(await h.Db(db => db.Locations.Where(l => l.Code == "P1").Select(l => l.ReconciliationRequired).SingleAsync()));
    }

    // ================================================================================================ CR-147: the request closes by itself; a flagged Buffer can be corrected
    private static async Task<(Guid Id, Guid RackId)> LastingDifferenceAsync(Harness h, Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> f, HttpClient admin)
    {
        await h.StockAsync("P1", RackKind.Full, 1);
        Assert.Equal(200, (await Put(admin, "P1", "PLC-02", "M9323", true)).Status);
        Assert.Equal(200, await Simulate(admin, "P1", "PLC-02", false));
        Assert.True(await WaitFor(async () => await SensorOf(admin, "P1") == false));
        Assert.Equal(1, await f.Services.RunAsync(s => s.EvaluateAsync()));
        return ((await h.Db(db => db.BufferMismatches.SingleAsync())).Id, (await h.Db(db => db.Racks.SingleAsync())).Id);
    }

    [Fact]
    public async Task CR147_when_the_sensor_agrees_again_the_request_is_closed_by_the_system_and_the_buffer_is_released()
    {
        var (h, f, admin) = await ArrangeAsync();
        await using var _ = f;
        await LastingDifferenceAsync(h, f, admin);
        Assert.Equal(200, await Simulate(admin, "P1", "PLC-02", true));                      // the rack is back (sensor off then on)
        Assert.True(await WaitFor(async () => await SensorOf(admin, "P1") == true));
        await f.Services.RunAsync(s => s.EvaluateAsync());                                    // no button pressed
        var m = await h.Db(db => db.BufferMismatches.SingleAsync());
        Assert.Equal(BufferMismatchStatus.Resolved, m.Status); Assert.Equal("system", m.ResolvedBy);
        Assert.False(await h.Db(db => db.Locations.Where(l => l.Code == "P1").Select(l => l.ReconciliationRequired).SingleAsync()));
    }

    [Fact]
    public async Task CR147_an_agreement_shorter_than_the_stable_time_does_not_close_the_request()
    {
        var (h, f, admin) = await ArrangeAsync(clearStableSeconds: "3600");
        await using var _ = f;
        await LastingDifferenceAsync(h, f, admin);
        Assert.Equal(200, await Simulate(admin, "P1", "PLC-02", true));
        Assert.True(await WaitFor(async () => await SensorOf(admin, "P1") == true));
        await f.Services.RunAsync(s => s.EvaluateAsync());                                    // a flicker: not stable yet
        Assert.Equal(BufferMismatchStatus.Open, (await h.Db(db => db.BufferMismatches.SingleAsync())).Status);
        Assert.True(await h.Db(db => db.Locations.Where(l => l.Code == "P1").Select(l => l.ReconciliationRequired).SingleAsync()));
    }

    [Fact]
    public async Task CR147_a_flagged_buffer_can_be_corrected_by_removing_the_rack_and_it_then_closes_by_itself()
    {
        var (h, f, admin) = await ArrangeAsync();
        await using var _ = f;
        var (_, rackId) = await LastingDifferenceAsync(h, f, admin);                          // the stock has a rack, the sensor does not: used to have no way out
        var del = await admin.SendJsonAsync(HttpMethod.Delete, $"/api/inventory/racks/{rackId}?reason=taken%20away%20by%20hand");
        Assert.Equal(200, del.Status);
        Assert.Equal(0, await h.Db(db => db.Racks.CountAsync()));
        await f.Services.RunAsync(s => s.EvaluateAsync());
        Assert.Equal(BufferMismatchStatus.Resolved, (await h.Db(db => db.BufferMismatches.SingleAsync())).Status);
        Assert.False(await h.Db(db => db.Locations.Where(l => l.Code == "P1").Select(l => l.ReconciliationRequired).SingleAsync()));
    }

    [Fact]
    public async Task CR147_a_flagged_buffer_accepts_a_rack_but_another_flagged_location_keeps_the_stop()
    {
        var (h, f, admin) = await ArrangeAsync();
        await using var _ = f;
        await LastingDifferenceAsync(h, f, admin);
        await h.Db(async db => { { var p1 = await db.Locations.SingleAsync(l => l.Code == "P1"); p1.Configure(p1.Name, 2, p1.AllowedRackKind, p1.Enabled, p1.RequiresPlcPermission, h.Clock.UtcNow); } await db.SaveChangesAsync(); return 0; });
        var add = await admin.SendJsonAsync(HttpMethod.Post, "/api/inventory/racks", new { locationCode = "P1", rackKind = "Full", reason = "found on site" });
        Assert.Equal(201, add.Status);
        await h.Db(async db => { (await db.Locations.SingleAsync(l => l.Code == "A1")).SetReconciliationRequired(true, h.Clock.UtcNow); await db.SaveChangesAsync(); return 0; });
        var refused = await admin.SendJsonAsync(HttpMethod.Post, "/api/inventory/racks", new { locationCode = "A1", rackKind = "Full", reason = "x" });
        Assert.Equal("LOCATION_RECONCILIATION_REQUIRED", refused.Root.ErrorCode());           // a station keeps the stop
    }
}

internal static class Cr142Extensions
{
    public static async Task<T> RunAsync<T>(this IServiceProvider sp, Func<BufferSensorService, Task<T>> action)
    {
        await using var scope = sp.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<BufferSensorService>());
    }
}
