using Microsoft.Extensions.DependencyInjection;
using Microsoft.EntityFrameworkCore;
using WCS.Application.Support;
using WCS.Domain.Users;
using WCS.Infrastructure.Persistence;
using WCS.Tests.Support;

namespace WCS.Tests.Integration;

/// <summary>CR-139: the operator support diagnosis. The rules are pure (snapshot in, findings out); the endpoint is read-only and open to Admin and Operator.</summary>
[Collection("Database")]
public class Cr139SupportTests(DatabaseFixture fixture)
{
    private static SupportSnapshot Healthy() => new(DateTimeOffset.UtcNow, true, false, null, "Simulator", true, null, "Connected", false, 2, 2, null,
        [new SupportPlc("PLC-01", "Connected", null, "Running", 0)], [], 0, 0, 0, 0, null, 30, 15);

    [Fact]
    public void A_healthy_snapshot_has_no_finding()
    {
        var r = SupportEvaluator.Evaluate(Healthy());
        Assert.Equal(SupportSeverity.Ok, r.Overall);
        Assert.Empty(r.Findings);
        Assert.All(r.Checks, c => Assert.Equal(SupportSeverity.Ok, c.Status));
    }

    [Fact]
    public void Each_problem_gives_its_code_with_evidence()
    {
        var s = Healthy() with
        {
            RcsDispatchAllowed = false, RcsDispatchCode = "RCS_NOT_CONNECTED", FleetConnection = "Disconnected", FleetErrorCode = "RCS_TIMEOUT",
            Plcs = [new("PLC-01", "Disconnected", "PLC_TIMEOUT", null, 0), new("PLC-02", "Connected", null, "Failing", 0), new("PLC-03", "NeedsConfiguration", null, null, 2), new("PLC-04", "Disabled", null, null, 0)],
            LowBatteryAmrs = [("1001", 12)], StuckTasks = 2, FailedTasks24h = 1, ReconcileTasks = 1, RecentErrors = 4, TopErrorCode = "X",
        };
        var r = SupportEvaluator.Evaluate(s);
        var codes = r.Findings.Select(f => f.Code).ToHashSet();
        foreach (var c in new[] { SupportCodes.RcsNotConnected, SupportCodes.RcsFleetDisconnected, SupportCodes.PlcDisconnected, SupportCodes.PlcHeartbeat, SupportCodes.PlcNeedsConfig,
                     SupportCodes.PlcDisabled, SupportCodes.AmrLowBattery, SupportCodes.TaskStuck, SupportCodes.TaskFailed, SupportCodes.Reconcile, SupportCodes.RecentErrors })
            Assert.Contains(c, codes);
        Assert.Equal(SupportSeverity.Error, r.Overall);
        Assert.All(r.Findings, f => Assert.NotEmpty(f.Evidence));
        Assert.Equal("PLC_TIMEOUT", r.Findings.First(f => f.Code == SupportCodes.PlcDisconnected).Evidence["errorCode"]);
    }

    [Fact]
    public void CR140_a_held_station_and_a_waiting_order_nobody_asks_for_are_reported_with_evidence()
    {
        var s = Healthy() with
        {
            HeldStations = [new SupportItem("D2", "AgvAssigned", 905, "0829b576")],
            OrphanOrders = [new SupportItem("A4", "Waiting", 11, "e961d7ab")],
        };
        var r = SupportEvaluator.Evaluate(s);
        var held = Assert.Single(r.Findings, f => f.Code == SupportCodes.StationHeld);
        Assert.Equal("D2", held.Subject); Assert.Equal("AgvAssigned", held.Evidence["state"]); Assert.Equal("905", held.Evidence["minutes"]); Assert.Equal("0829b576", held.Evidence["order"]);
        var orphan = Assert.Single(r.Findings, f => f.Code == SupportCodes.OrderOrphan);
        Assert.Equal("A4", orphan.Subject);
        Assert.Equal(SupportSeverity.Warning, r.Overall);
        Assert.Equal(SupportSeverity.Ok, SupportEvaluator.Evaluate(Healthy()).Overall);   // nothing held, nothing orphan
    }

    [Fact]
    public async Task Operator_can_diagnose_anonymous_cannot_and_nothing_but_an_audit_row_is_written()
    {
        await using var h = await Harness.CreateAsync(fixture);
        await h.SeedStandardAsync();
        await using var f = new DbApiFactory(fixture);
        using (var scope = f.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<WcsDbContext>();
            db.Users.Add(TestUsers.Make("op1", UserRole.Operator));
            await db.SaveChangesAsync();
        }
        Assert.Equal(401, (await f.CreateClient().WithClientHeader().SendJsonAsync(HttpMethod.Post, "/api/support/diagnose")).Status);

        var op = f.CreateClient().WithClientHeader();
        Assert.Equal(200, await op.LoginAsync("op1"));
        var before = await Counts(f);
        var res = await op.SendJsonAsync(HttpMethod.Post, "/api/support/diagnose");
        Assert.Equal(200, res.Status);
        var data = res.Root.GetProperty("data");
        Assert.True(data.TryGetProperty("overall", out _));
        Assert.True(data.GetProperty("checks").GetArrayLength() >= 6);
        Assert.DoesNotContain("192.168", res.Raw);
        var filtered = await op.SendJsonAsync(HttpMethod.Post, "/api/support/diagnose?area=Plc");
        Assert.All(filtered.Root.GetProperty("data").GetProperty("checks").EnumerateArray(), c => Assert.Equal("Plc", c.GetProperty("area").GetString()));
        var after = await Counts(f);
        Assert.Equal(before.Tasks, after.Tasks); Assert.Equal(before.Racks, after.Racks);
        Assert.Equal(before.Audit + 2, after.Audit);
    }

    private static async Task<(int Tasks, int Racks, int Audit)> Counts(DbApiFactory f)
    {
        using var scope = f.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<WcsDbContext>();
        return (await db.Tasks.CountAsync(), await db.Racks.CountAsync(), await db.AuditLog.CountAsync());
    }
}
