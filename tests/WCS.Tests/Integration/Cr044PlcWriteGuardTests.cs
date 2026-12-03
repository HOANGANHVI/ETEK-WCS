using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using WCS.Application.Plc;
using WCS.Domain.Plc;
using WCS.Domain.Users;
using WCS.Infrastructure.Persistence;
using WCS.Infrastructure.Plc;
using WCS.Infrastructure.Plc.Mc;
using WCS.Infrastructure.Simulation;
using WCS.Tests.Support;

namespace WCS.Tests.Integration;

/// <summary>CR-044 / CR-125: the write policy of a real PLC. CR-125: the Admin write approval decides (no deployment declaration); a register the PLC writes is never written. Nothing is connected.</summary>
public class PlcWriteGuardPolicyTests
{
    private static IConfigurationRoot Shipped => new ConfigurationBuilder().AddJsonFile("api.appsettings.json").Build();

    /// <summary>Real read/write with every key, as the application ships the rest.</summary>
    private static PlcRuntimeOptions Real()
    {
        var o = Shipped.GetSection("Plc").Get<PlcRuntimeOptions>()!;
        o.Mode = PlcRuntimeMode.RealReadWrite; o.AllowLiveConnection = true; o.Write.Enabled = true;
        return o;
    }

    private static IoPointRef Point(string address, string signal = "Request_Ack", PlcDataType type = PlcDataType.Int, int? words = null, bool approved = true) =>
        new(Guid.NewGuid(), "PLC-01", "A1", signal, PlcSignalDirection.SoftwareToPlc, type, address, words, type == PlcDataType.String ? "ASCII" : null, approved, "Command");
    private static IoPointRef Input(string address, string station = "A1", string plc = "PLC-01") =>
        new(Guid.NewGuid(), plc, station, "PLC_MissionRequest", PlcSignalDirection.PlcToSoftware, PlcDataType.Int, address, null, null, false, "Command");

    [Fact]
    public void CR125_an_approved_point_is_written_without_any_deployment_declaration()
    {
        var o = Real();
        Assert.Empty(o.Write.AllowList);
        Assert.True(WritePolicy.Evaluate(o, Point("D1600")).Allowed);                                  // the register of the WCS -> PLC handshake, approved by the Admin
        Assert.Equal("WRITE_NOT_ALLOWED", WritePolicy.Evaluate(o, Point("D1600", approved: false)).Code); // without the Admin approval: refused
        Assert.Equal("ADDRESS_NOT_APPROVED", WritePolicy.Evaluate(o, Point("D1600") with { Pollable = false }).Code);
        o.Write.AllowListText = "garbage"; o.Write.ReservedAddresses.Add("D1600-D1601");                    // old .env lines are ignored
        Assert.True(WritePolicy.Evaluate(o, Point("D1600")).Allowed);
    }

    [Fact]
    public void CR125_a_register_the_PLC_writes_is_never_written_even_when_approved()
    {
        var o = Real();
        var inputs = new[] { Input("D1500"), Input("D1501"), Input("D1502"), Input("D1520", "A3") };
        foreach (var address in new[] { "D1500", "D1501", "D1502", "D1520" })
        {
            var p = Point(address);
            Assert.Equal(PlcWriteGuard.InputRegister, WritePolicy.Evaluate(o, p, plcPoints: [p, .. inputs]).Code);
            Assert.Equal(PlcWriteGuard.InputRegister, WritePolicy.Evaluate(o, p, forHandshake: true, plcPoints: [p, .. inputs]).Code);
        }
        var spanning = Point("D1498", type: PlcDataType.String, words: 4);                               // reaches D1500
        Assert.Equal(PlcWriteGuard.InputRegister, WritePolicy.Evaluate(o, spanning, plcPoints: [spanning, .. inputs]).Code);
        foreach (var p in new[] { Point("D1503"), Point("D1600"), Point("D1601") }) Assert.True(WritePolicy.Evaluate(o, p, plcPoints: [p, .. inputs]).Allowed, p.Address);
        var other = Point("D1500") with { PlcId = "PLC-02" };                                             // another PLC: its own registers
        Assert.True(WritePolicy.Evaluate(o, other, plcPoints: [other, .. inputs]).Allowed);
        Assert.Equal(PlcWriteGuard.InputRegister, WritePolicy.Evaluate(o, Point("X?1")).Code);           // an address that cannot be read
    }

    [Fact]
    public void The_simulator_is_not_affected_and_read_only_stays_read_only()
    {
        var p = Point("D1600", "AGV_ID", approved: false);
        var sim = Shipped.GetSection("Plc").Get<PlcRuntimeOptions>()!;
        Assert.Equal(PlcRuntimeMode.Simulator, sim.Mode);
        Assert.True(WritePolicy.Evaluate(sim, p).Allowed);
        var ro = Real(); ro.Mode = PlcRuntimeMode.RealReadOnly;
        Assert.Equal("READ_ONLY", WritePolicy.Evaluate(ro, Point("D100")).Code);
    }
}

/// <summary>CR-044 against the MC mock server and a real database: nothing reaches the PLC without a declaration, and every decision is audited.</summary>
[Collection("Database")]
public class Cr044PlcWriteGuardTests(DatabaseFixture fixture)
{
    private static readonly McRoute Route = new(0, 255, 1023, 0);

    private static Dictionary<string, string?> Keys(string mode = "RealReadWrite") => new()
    {
        ["Plc:Mode"] = mode, ["Plc:AllowLiveConnection"] = "true", ["Plc:Write:Enabled"] = "true", ["Plc:ReconnectInitialDelayMs"] = "50", ["Plc:ReconnectMaxDelayMs"] = "200", ["Plc:SimulatorPollingIntervalMs"] = "40",
    };

    private sealed class BrokenAudit : IPlcWriteAudit
    {
        public Task RecordAsync(PlcWriteAuditRecord record, CancellationToken ct = default) => throw new InvalidOperationException("audit store unavailable");
    }

    private async Task<(Harness H, WebApplicationFactory<Program> F, HttpClient Admin, HttpClient Op)> BootAsync(MelsecMcMockServer plc, Dictionary<string, string?> cfg, bool brokenAudit = false)
    {
        var h = await Harness.CreateAsync(fixture);
        var f0 = new DbApiFactory(fixture);
        using (var scope = f0.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<WcsDbContext>();
            db.Users.Add(TestUsers.Make("admin1", UserRole.Admin)); db.Users.Add(TestUsers.Make("op1", UserRole.Operator));
            await db.SaveChangesAsync();
            await scope.ServiceProvider.GetRequiredService<PlcCatalogSeeder>().SeedAsync();
        }
        await f0.DisposeAsync();
        var f = new DbApiFactory(fixture).WithWebHostBuilder(b =>
        {
            b.ConfigureAppConfiguration((_, c) => c.AddInMemoryCollection(cfg));
            if (brokenAudit) b.ConfigureTestServices(s => s.AddSingleton<IPlcWriteAudit, BrokenAudit>());
        });
        await f.Services.GetRequiredService<IPlcRuntime>().StartAsync();
        HttpClient Client() => f.CreateClient().WithClientHeader();
        var admin = Client(); Assert.Equal(200, await admin.LoginAsync("admin1"));
        var op = Client(); Assert.Equal(200, await op.LoginAsync("op1"));
        Assert.Equal(200, (await admin.SendJsonAsync(HttpMethod.Put, "/api/plc/connections/PLC-01", new
        {
            ipAddress = "127.0.0.1", port = plc.Port, protocol = "McProtocol3EBinaryTcp", networkNumber = 0, pcNumber = 255, moduleIoNumber = 1023, plcStationNumber = 0,
            monitoringTimer = 16, timeoutMs = 300, pollingIntervalMs = 50, enabled = true,
        })).Status);
        return (h, f, admin, op);
    }

    private static async Task ConfigureAsync(Harness h, HttpClient admin, params (string Signal, string Address)[] points)
    {
        foreach (var (signal, address) in points)
        {
            var id = await h.Db(db => db.StationIoPoints.AsNoTracking().Where(p => p.PlcId == "PLC-01" && p.StationId == "A1" && p.SignalName == signal).Select(p => p.Id).SingleAsync());
            Assert.Equal(200, (await admin.SendJsonAsync(HttpMethod.Put, $"/api/plc/points/{id}/address", new { address })).Status);
            Assert.Equal(200, (await admin.SendJsonAsync(HttpMethod.Post, $"/api/plc/points/{id}/write-approval", new { decision = "Approve" })).Status);
        }
    }

    private static Task<(int Status, JsonElement Root, string Raw)> Write(HttpClient c, string signal, object value) =>
        c.SendJsonAsync(HttpMethod.Post, $"/api/plc/stations/A1/signals/{signal}/test-write", new { value });

    private static int Writes(MelsecMcMockServer plc) => plc.ReceivedFrames.Select(x => McFrame.ParseRequest(x)).Count(r => r.Command == McFrame.CommandBatchWrite);

    private static async Task<bool> WaitFor(Func<bool> condition, int ms = 8000)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < ms) { if (condition()) return true; await Task.Delay(30); }
        return condition();
    }

    private static Task<bool> ConnectedAsync(WebApplicationFactory<Program> f) => WaitFor(() => f.Services.GetRequiredService<IPlcRuntime>().Worker("PLC-01")?.Status(false).State == "Connected");

    private static Task<List<AuditEntry>> AuditAsync(Harness h) => h.Db(db => db.AuditLog.AsNoTracking().Where(a => a.Action.StartsWith("PLC_WRITE")).OrderBy(a => a.OccurredAt).ToListAsync());

    [Fact]
    public async Task CR125_an_approved_point_is_written_without_a_declaration_and_reading_goes_on()
    {
        await using var plc = new MelsecMcMockServer { ExpectedRoute = Route }; plc.Start();
        var (h, f, admin, _) = await BootAsync(plc, Keys());                                   // nothing declared in the deployment configuration
        await using var _h = h; using var _f = f;
        plc.SetWord(1600, 42);
        await ConfigureAsync(h, admin, ("Request_Ack", "M101"), ("AGV_ID", "D1600"));
        Assert.True(await ConnectedAsync(f));
        var runtime = f.Services.GetRequiredService<IPlcRuntime>();
        Assert.True(await WaitFor(() => runtime.Handler("A1")!.Read("AGV_ID") is { Value.Value: 42 }), "the point is not read");
        Assert.Equal(200, (await Write(admin, "Request_Ack", true)).Status);
        Assert.True(plc.GetBit(101));
        var audit = await AuditAsync(h);
        Assert.Equal(["PLC_WRITE_AUTHORIZED", "PLC_WRITE_RESULT"], audit.Select(x => x.Action).ToArray());
    }

    [Fact]
    public async Task A_declared_point_is_written_and_the_authorization_and_the_result_are_audited()
    {
        await using var plc = new MelsecMcMockServer { ExpectedRoute = Route }; plc.Start();
        var (h, f, admin, _) = await BootAsync(plc, Keys().Declare(("PLC-01", "A1", "AGV_ID", "D1700")));
        await using var _h = h; using var _f = f;
        await ConfigureAsync(h, admin, ("AGV_ID", "D1700"));
        Assert.True(await ConnectedAsync(f));
        Assert.Equal(200, (await Write(admin, "AGV_ID", 7)).Status);
        Assert.Equal((ushort)7, plc.GetWord(1700)); Assert.Equal(1, Writes(plc));
        var audit = await AuditAsync(h);
        Assert.Equal(["PLC_WRITE_AUTHORIZED", "PLC_WRITE_RESULT"], audit.Select(x => x.Action).ToArray());
        Assert.All(audit, x => { Assert.Equal((AuditResult.Success, "admin1"), (x.Result, x.Actor)); Assert.Contains("D1700", x.Detail); Assert.Contains("= 7", x.Detail); });
    }

    [Fact]
    public async Task A_write_that_cannot_be_audited_is_not_sent()
    {
        await using var plc = new MelsecMcMockServer { ExpectedRoute = Route }; plc.Start();
        var (h, f, admin, _) = await BootAsync(plc, Keys().Declare(("PLC-01", "A1", "AGV_ID", "D1700")), brokenAudit: true);
        await using var _h = h; using var _f = f;
        await ConfigureAsync(h, admin, ("AGV_ID", "D1700"));
        Assert.True(await ConnectedAsync(f));
        Assert.Equal(PlcWriteGuard.AuditUnavailable, (await Write(admin, "AGV_ID", 7)).Root.ErrorCode());
        Assert.Equal(0, Writes(plc));
    }

    [Fact]
    public async Task The_connection_worker_refuses_an_address_a_caller_makes_up()
    {
        await using var plc = new MelsecMcMockServer { ExpectedRoute = Route }; plc.Start();
        var (h, f, admin, _) = await BootAsync(plc, Keys());
        await using var _h = h; using var _f = f;
        await ConfigureAsync(h, admin, ("AGV_ID", "D1700"), ("Request_Ack", "M101"));
        Assert.True(await ConnectedAsync(f));
        var runtime = f.Services.GetRequiredService<IPlcRuntime>();
        var worker = runtime.Worker("PLC-01")!;
        var configured = runtime.Handler("A1")!.Find("AGV_ID")!;
        var invented = await worker.EnqueueWriteAsync(configured with { Address = "D1800" }, PointValue.OfInt(1));   // the worker writes only its configured points
        Assert.Equal((false, PlcWriteGuard.UnknownPoint), (invented.Success, invented.Code));
        Assert.Equal(0, Writes(plc));
    }

    [Theory]
    [InlineData("RealReadOnly", "READ_ONLY")]
    public async Task A_read_only_deployment_refuses_and_audits(string mode, string code)
    {
        await using var plc = new MelsecMcMockServer { ExpectedRoute = Route }; plc.Start();
        var (h, f, admin, _) = await BootAsync(plc, Keys(mode).Declare(("PLC-01", "A1", "AGV_ID", "D1700")));
        await using var _h = h; using var _f = f;
        await ConfigureAsync(h, admin, ("AGV_ID", "D1700"));
        Assert.True(await ConnectedAsync(f));
        Assert.Equal(code, (await Write(admin, "AGV_ID", 7)).Root.ErrorCode());
        Assert.Equal(0, Writes(plc));
        Assert.Equal("PLC_WRITE_DENIED", Assert.Single(await AuditAsync(h)).Action);
    }

    [Fact]
    public async Task A_write_request_refused_by_the_role_or_by_the_API_is_audited_too()
    {
        await using var plc = new MelsecMcMockServer { ExpectedRoute = Route }; plc.Start();
        var (h, f, admin, op) = await BootAsync(plc, Keys());
        await using var _h = h; using var _f = f;
        Assert.Equal(403, (await Write(op, "AGV_ID", 7)).Status);
        Assert.Equal(401, (await Write(f.CreateClient().WithClientHeader(), "AGV_ID", 7)).Status);
        var denied = await AuditAsync(h);
        Assert.Equal(["op1", null], denied.Select(x => x.Actor).ToArray());
        Assert.All(denied, x => Assert.Equal(AuditResult.Denied, x.Result));
        Assert.Equal("IO_POINT_NOT_FOUND", (await Write(admin, "No_Such_Signal", 1)).Root.ErrorCode());
        Assert.Equal("VALUE_INVALID", (await Write(admin, "AGV_ID", "text")).Root.ErrorCode());
        Assert.Equal(2, await h.Db(db => db.AuditLog.CountAsync(x => x.Action == "PLC_TEST_WRITE" && x.Result != AuditResult.Success)));
        Assert.Equal(0, Writes(plc));
    }

    [Fact]
    public async Task The_simulator_writes_as_before_without_a_declaration()
    {
        await using var plc = new MelsecMcMockServer { ExpectedRoute = Route }; plc.Start();
        var (h, f, admin, _) = await BootAsync(plc, Keys("Simulator"));
        await using var _h = h; using var _f = f;
        await ConfigureAsync(h, admin, ("AGV_ID", "D1600"));
        Assert.True(await ConnectedAsync(f));
        Assert.Equal(200, (await Write(admin, "AGV_ID", 7)).Status);
        Assert.Equal(0, plc.ReceivedFrames.Count);   // the mock PLC is never contacted in the simulator
        Assert.Empty(await AuditAsync(h));
    }
}
