using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using WCS.Application.Abstractions;
using WCS.Application.Common;
using WCS.Application.Config;
using WCS.Application.Fleet;
using WCS.Application.Plc;
using WCS.Application.RealDispatch;
using WCS.Application.RuntimeSettings;
using WCS.Domain.Common;
using WCS.Domain.Plc;
using WCS.Domain.Rcs;
using WCS.Domain.Users;
using WCS.Tests.Support;

namespace WCS.Tests.Integration;

/// <summary>
/// CR-081 – the switches that used to live in the deployment .env file are changed by an Admin and used without a restart. Verified with a MOCK of the RCS API and the simulators only:
/// nothing here proves anything about a real RCS, AMR or PLC. All mapping values are TEST values.
/// </summary>
[Collection("Database")]
public class Cr081RuntimeSettingsTests(DatabaseFixture fixture)
{
    private const string Token = "tok-123", Secret = "cb-secret-81", CbPath = "/rcs/agv/agvCallbackService/agvCallback";

    private static RuntimeSettingsService Settings(Harness h) => h.Services.GetRequiredService<RuntimeSettingsService>();
    private static RealDispatchOptions Real(Harness h) => h.Services.GetRequiredService<IOptions<RealDispatchOptions>>().Value;

    private static RealRcsSettings Complete(bool callback = false, int port = 0)
    {
        var locations = new[] { "A1", "A2", "B1", "B2", "F1", "F2", "F3", "F4", "F5" }.ToDictionary(c => c, c => new LocationMapping { PositionCode = "P-" + c, Type = "00" });
        var processes = new[] { "Bp01", "Bp02", "Bp03", "Bp05", "Bp06" }.ToDictionary(f => f, _ => new ProcessMapping { TaskTyp = "F01", PositionPath = ["Source", "Request"] });
        return new RealRcsSettings("/rcms/services/rest/hikRpcService", "WCS", 2, port, "", 15, locations, processes, null, callback, "X-Rcs-Callback-Token", []);
    }

    private static Task SaveConnection(Harness h, int port) => h.Scoped<int>(async sp =>
    {
        await sp.GetRequiredService<ConnectionConfigService>().UpdateRcsAsync(
            new UpdateRcsCommand(true, new RcsSettings("MockRCS", "127.0.0.1", port, "http://127.0.0.1", ConnectionOptions.AuthToken, null, 5000), null, false, Token, false, "test"));
        return 0;
    });

    private static Task<ModeTransitionResult> Switch(Harness h, ExecutionMode to, bool acceptWarnings) => h.Scoped(sp =>
        sp.GetRequiredService<IExecutionModeService>().TransitionAsync(new ModeTransitionRequest(Guid.NewGuid().ToString("N"), to, "site test", to == ExecutionMode.Real, acceptWarnings), "admin"));

    [Fact]
    public async Task Saved_settings_are_used_at_once_keep_the_secret_protected_and_survive_a_restart()
    {
        await using var h = await Harness.CreateAsync(fixture);
        Assert.Empty(Real(h).Locations);
        await Settings(h).SaveRealRcsAsync(Complete(callback: true), Secret, "first set-up", "admin");

        Assert.Equal("P-F1", Real(h).Locations["f1"].PositionCode);                      // used without a restart, codes are not case sensitive
        Assert.Equal(Secret, Real(h).Callback.SharedSecret);
        var row = await h.Db(db => db.RuntimeSettings.SingleAsync());
        Assert.NotEqual(Secret, row.ProtectedSecret); Assert.DoesNotContain(Secret, row.SettingsJson);
        var audit = await h.Db(db => db.AuditLog.SingleAsync(a => a.Action == "RUNTIME_SETTINGS_SAVE"));
        Assert.Equal("admin", audit.Actor); Assert.Contains("first set-up", audit.Detail);
        Assert.DoesNotContain(Secret, $"{audit.Detail}{audit.BeforeJson}{audit.AfterJson}");
        var view = await Settings(h).GetAsync();
        Assert.True(view.CallbackSecretSet); Assert.True(view.RealRcs.Saved); Assert.DoesNotContain(Secret, JsonSerializer.Serialize(view));

        await Settings(h).SaveRealRcsAsync(Complete(callback: true), null, "keep the secret", "admin");
        Assert.Equal(Secret, Real(h).Callback.SharedSecret);
        await h.RestartAsync();
        await Settings(h).EnsureLoadedAsync();
        Assert.Equal("P-F5", Real(h).Locations["F5"].PositionCode); Assert.Equal(Secret, Real(h).Callback.SharedSecret);
        await Settings(h).SaveRealRcsAsync(Complete(callback: false), "", "remove the secret", "admin");
        Assert.Equal("", Real(h).Callback.SharedSecret);
    }

    [Fact]
    public async Task Invalid_settings_change_nothing_and_a_reason_is_required()
    {
        await using var h = await Harness.CreateAsync(fixture);
        var bad = Complete(); bad.Locations["F1"].Type = "99";
        Assert.Equal("SETTINGS_INVALID", (await Assert.ThrowsAsync<AppException>(() => Settings(h).SaveRealRcsAsync(bad, null, "x", "admin"))).Code);
        Assert.Equal("SETTINGS_INVALID", (await Assert.ThrowsAsync<AppException>(() => Settings(h).SaveRealRcsAsync(Complete(callback: true), null, "x", "admin"))).Code);   // callback on without any authentication
        Assert.Equal("SETTINGS_INVALID", (await Assert.ThrowsAsync<AppException>(() => Settings(h).SaveRealRcsAsync(Complete() with { CallbackAllowedSources = ["not-an-address"] }, null, "x", "admin"))).Code);
        Assert.Equal("REASON_REQUIRED", (await Assert.ThrowsAsync<AppException>(() => Settings(h).SaveRealRcsAsync(Complete(), null, " ", "admin"))).Code);
        Assert.Equal(0, await h.Db(db => db.RuntimeSettings.CountAsync()));
        Assert.Empty(Real(h).Locations);
    }

    [Fact]
    public async Task Real_mode_is_reached_with_saved_settings_only_warnings_must_be_accepted_and_a_task_reaches_the_RCS()
    {
        await using var rcs = await MockRcsServer.StartAsync(Token);
        await using var h = await Harness.CreateAsync(fixture, null, new Dictionary<string, string?> { ["Rcs:Dispatch:Mode"] = "RcsManaged" });   // the RCS chooses the AMR (test AGV codes exceed the API limit)
        await h.SeedStandardAsync(bufferCapacity: 20);
        await h.StockAsync("F1", RackKind.Full, 3);
        await h.Scoped<int>(async sp => { await sp.GetRequiredService<IExecutionModeService>().InitializeAsync(); return 0; });

        await SaveConnection(h, rcs.Port);
        var missing = await Switch(h, ExecutionMode.Real, acceptWarnings: true);         // accepting warnings never covers a missing mapping
        Assert.False(missing.Succeeded); Assert.Contains(missing.Failed, c => c.Code == "LOCATION_MAPPING" && !c.Warning);
        Assert.DoesNotContain(missing.Failed, c => c.Warning);

        await Settings(h).SaveRealRcsAsync(Complete(), null, "mapping", "admin");
        var readiness = await h.Scoped(sp => sp.GetRequiredService<IExecutionModeService>().ReadinessAsync(ExecutionMode.Real));
        Assert.True(readiness.CanSwitch);
        Assert.All(readiness.Conditions.Where(c => !c.Ok), c => Assert.True(c.Warning));
        var refused = await Switch(h, ExecutionMode.Real, acceptWarnings: false);
        Assert.False(refused.Succeeded); Assert.Contains(refused.Failed, c => c.Code == "CALLBACK_CONFIG");

        var done = await Switch(h, ExecutionMode.Real, acceptWarnings: true);
        Assert.True(done.Succeeded);
        var audit = await h.Db(db => db.AuditLog.SingleAsync(a => a.Action == "EXECUTION_MODE_CHANGE" && a.Result == AuditResult.Success));
        Assert.Contains("CALLBACK_CONFIG", audit.Detail);

        Assert.Equal(0, rcs.Count("genAgvSchedulingTask"));                              // switching sends nothing
        await h.CreateTaskAsync("BP05", "F5", "cr081-1");
        Assert.Equal(1, rcs.Count("genAgvSchedulingTask"));
        var body = rcs.Bodies("genAgvSchedulingTask").Single().RootElement;
        Assert.Equal("F01", body.GetProperty("taskTyp").GetString());
    }

    [Fact]
    public async Task The_fleet_source_follows_the_mode_and_can_be_set_to_Real_beforehand()
    {
        await using var h = await Harness.CreateAsync(fixture);
        var fleet = () => h.Services.GetRequiredService<IOptions<RcsFleetOptions>>().Value.Source;
        Assert.Equal("Simulator", fleet());
        var mode = h.Services.GetRequiredService<IExecutionModeProvider>();
        mode.Update(new ExecutionModeSnapshot(ExecutionMode.Real, true, false, null, h.Clock.UtcNow, "t"));
        Assert.Equal("Real", fleet());
        mode.Update(new ExecutionModeSnapshot(ExecutionMode.Simulator, true, false, null, h.Clock.UtcNow, "t"));
        Assert.Equal("Simulator", fleet());
        await Settings(h).SaveNetworkAsync(new NetworkSettings(false, "real"), "check the real list", "admin");
        Assert.Equal("Real", fleet());
        Assert.Equal("SETTINGS_INVALID", (await Assert.ThrowsAsync<AppException>(() => Settings(h).SaveNetworkAsync(new NetworkSettings(false, "Both"), "x", "admin"))).Code);
    }

    [Fact]
    public async Task The_network_probe_is_switched_without_a_restart()
    {
        await using var h = await Harness.CreateAsync(fixture);
        var probe = h.Services.GetRequiredService<IConnectionProbe>();
        Assert.Equal(ConnectionTestOutcome.Simulated, (await probe.ProbeAsync(ConnectionKind.Rcs, "127.0.0.1", 1, TimeSpan.FromSeconds(2))).Outcome);
        await Settings(h).SaveNetworkAsync(new NetworkSettings(true, "Simulator"), "site check", "admin");
        Assert.NotEqual(ConnectionTestOutcome.Simulated, (await probe.ProbeAsync(ConnectionKind.Rcs, "127.0.0.1", 1, TimeSpan.FromSeconds(2))).Outcome);
    }

    [Fact]
    public async Task The_PLC_switches_need_a_confirmation_for_a_real_PLC_and_do_not_open_the_write_guard()
    {
        await using var h = await Harness.CreateAsync(fixture, null, new Dictionary<string, string?> { ["Plc:Write:ReservedAddresses:0"] = "D1600" });
        var real = new PlcSwitchSettings(PlcRuntimeMode.RealReadWrite, true, true);
        Assert.Equal("PLC_REAL_NOT_CONFIRMED", (await Assert.ThrowsAsync<AppException>(() => Settings(h).SavePlcAsync(real, false, false, "x", "admin"))).Code);
        var options = h.Services.GetRequiredService<IOptions<PlcRuntimeOptions>>();
        Assert.Equal(PlcRuntimeMode.Simulator, options.Value.Mode);

        await Settings(h).SavePlcAsync(real, true, false, "supervised", "admin");
        Assert.Equal((PlcRuntimeMode.RealReadWrite, true, true), (options.Value.Mode, options.Value.AllowLiveConnection, options.Value.Write.Enabled));
        // Q2: the declaration list and the reserved registers stay in the deployment configuration and keep refusing
        var point = new IoPointRef(Guid.NewGuid(), "PLC-01", "A1", "Signal", PlcSignalDirection.SoftwareToPlc, PlcDataType.Int, "D1600", null, null, true, "g", true);
        Assert.Equal(PlcWriteGuard.Reserved, PlcWriteGuard.Check(options.Value, point)?.Code);
        Assert.Equal(PlcWriteGuard.NotDeclared, PlcWriteGuard.Check(options.Value, point with { Address = "D100" })?.Code);
    }

    [Fact]
    public async Task The_simulated_PLC_is_not_combined_with_the_automatic_integration_in_Production()
    {
        await using var h = await Harness.CreateAsync(fixture, null, new Dictionary<string, string?> { ["Plc:Integration:Enabled"] = "true" });
        var e = await Assert.ThrowsAsync<AppException>(() => Settings(h).SavePlcAsync(new PlcSwitchSettings(PlcRuntimeMode.Simulator, false, false), false, production: true, "x", "admin"));
        Assert.Equal("PLC_SIMULATOR_WITH_INTEGRATION", e.Code);
    }

    // ================================================================================================ the API (Admin only)
    private static async Task<(WebApplicationFactory<Program> F, HttpClient Admin, HttpClient Operator)> ApiAsync(DatabaseFixture db)
    {
        await db.ResetAsync();
        var f = new DbApiFactory(db).WithWebHostBuilder(b => b.UseEnvironment("Development"));
        using (var scope = f.Services.CreateScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<WCS.Infrastructure.Persistence.WcsDbContext>();
            context.Users.Add(TestUsers.Make("root", UserRole.Admin)); context.Users.Add(TestUsers.Make("oper", UserRole.Operator));
            await context.SaveChangesAsync();
        }
        async Task<HttpClient> As(string user)
        {
            var c = f.CreateClient().WithClientHeader();
            (await c.PostAsJsonAsync("/api/auth/login", new { username = user, password = TestUsers.Password })).EnsureSuccessStatusCode();
            return c;
        }
        return (f, await As("root"), await As("oper"));
    }

    [Fact]
    public async Task Only_an_Admin_reads_and_changes_the_settings_and_the_secret_is_never_returned()
    {
        var (f, admin, op) = await ApiAsync(fixture); await using var _f = f;
        Assert.Equal(403, (int)(await op.GetAsync("/api/runtime-settings")).StatusCode);
        Assert.Equal(403, (int)(await op.PutAsJsonAsync("/api/runtime-settings/network", new { settings = new { allowNetworkProbe = true, fleetSource = "Real" }, reason = "x" })).StatusCode);
        Assert.Equal(401, (int)(await f.CreateClient().GetAsync("/api/runtime-settings")).StatusCode);

        // the callback endpoint answers 404 while it is off, and as soon as an Admin switched it on it authenticates - no restart
        var rcs = f.CreateClient();
        var callback = new { reqCode = "c1", method = "start", taskCode = "unknown", robotCode = "1" };
        Assert.Equal(404, (int)(await rcs.PostAsJsonAsync(CbPath, callback)).StatusCode);
        var saved = await admin.PutAsJsonAsync("/api/runtime-settings/real-rcs", new { settings = Complete(callback: true), callbackSecret = Secret, reason = "callback on" });
        saved.EnsureSuccessStatusCode();
        Assert.DoesNotContain(Secret, await saved.Content.ReadAsStringAsync());
        Assert.DoesNotContain(Secret, await (await admin.GetAsync("/api/runtime-settings")).Content.ReadAsStringAsync());
        Assert.Equal(401, (int)(await rcs.PostAsJsonAsync(CbPath, callback)).StatusCode);
        rcs.DefaultRequestHeaders.Add("X-Rcs-Callback-Token", Secret);
        Assert.Equal(200, (int)(await rcs.PostAsJsonAsync(CbPath, callback)).StatusCode);

        // the simulator API does not exist in Real mode
        var task = Guid.NewGuid();
        var mode = f.Services.GetRequiredService<IExecutionModeProvider>();
        mode.Update(new ExecutionModeSnapshot(ExecutionMode.Real, true, false, null, DateTimeOffset.UtcNow, "t"));
        Assert.Equal(404, (int)(await admin.PostAsJsonAsync($"/api/simulator/tasks/{task}/advance", new { })).StatusCode);
    }

    [Fact]
    public async Task An_Admin_confirms_Pick_and_Drop_of_a_task_and_the_PLC_permission_rule_still_applies()
    {
        await using var h = await Harness.CreateAsync(fixture);
        await h.SeedStandardAsync(bufferCapacity: 20);
        await h.StockAsync("F1", RackKind.Full, 2);
        var task = (await h.CreateTaskAsync("BP05", "F5", "cr081-confirm")).Task;
        await h.TickAsync();
        await h.SignalAsync(task.Id, SignalKind.AgvStarted);

        Task<SignalResult> Confirm(SignalKind kind) => h.Scoped(sp => sp.GetRequiredService<ITaskOrchestrator>()
            .HandleSignalAsync(new TaskSignal(kind, task.Id, Source: ConfirmationSource.Operator, User: "root")));
        Assert.Equal(SignalOutcome.Rejected, (await Confirm(SignalKind.DropConfirmed)).Outcome);     // not before the pick
        Assert.Equal(SignalOutcome.Applied, (await Confirm(SignalKind.PickConfirmed)).Outcome);      // F1 needs no PLC permission
        Assert.Equal(SignalOutcome.Duplicate, (await Confirm(SignalKind.PickConfirmed)).Outcome);

        var (f, admin, op) = await ApiAsync(fixture); await using var _f = f;
        Assert.Equal(403, (int)(await op.PostAsync($"/api/tasks/{Guid.NewGuid()}/confirm-pick", null)).StatusCode);
        var unknown = await admin.PostAsync($"/api/tasks/{Guid.NewGuid()}/confirm-drop", null);
        unknown.EnsureSuccessStatusCode();
        Assert.Contains("Rejected", await unknown.Content.ReadAsStringAsync());
    }
}
