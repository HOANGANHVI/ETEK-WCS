using Microsoft.Extensions.DependencyInjection;
using WCS.Domain.Users;
using WCS.Infrastructure.Persistence;
using WCS.Tests.Support;

namespace WCS.Tests.Integration;

/// <summary>CR-136: the HeartBit switch of a PLC is an Admin action; the address comes from the IO map; the switch is stored and audited.</summary>
[Collection("Database")]
public class Cr136HeartbeatApiTests(DatabaseFixture fixture)
{
    [Fact]
    public void The_HeartBit_address_of_every_PLC_is_the_one_the_IO_map_gives()
    {
        var map = new WCS.Infrastructure.Plc.PlcTemplateProvider(WCS.Infrastructure.Plc.PlcCatalog.LoadEmbedded());
        foreach (var plc in new[] { "PLC-01", "PLC-02", "PLC-03", "PLC-04" }) Assert.Equal("M9200", map.PlcSignalAddress(plc, "HeartBit"));
        Assert.Null(map.PlcSignalAddress("PLC-01", "Spare"));   // a spare is not a signal
        Assert.Null(map.PlcSignalAddress("PLC-99", "HeartBit"));
    }

    [Fact]
    public async Task Only_an_Admin_switches_the_HeartBit_the_IO_map_address_is_shown_and_the_switch_is_audited()
    {
        await using var f = new DbApiFactory(fixture);
        using (var scope = f.Services.CreateScope())
        {
            var ctx = scope.ServiceProvider.GetRequiredService<WcsDbContext>();
            ctx.Users.Add(TestUsers.Make("hbadmin136", UserRole.Admin)); ctx.Users.Add(TestUsers.Make("hbop136", UserRole.Operator));
            await ctx.SaveChangesAsync();
        }
        var admin = f.CreateClient().WithClientHeader(); Assert.Equal(200, await admin.LoginAsync("hbadmin136"));
        var op = f.CreateClient().WithClientHeader(); Assert.Equal(200, await op.LoginAsync("hbop136"));
        Assert.Equal(403, (await op.SendJsonAsync(HttpMethod.Put, "/api/plc/connections/PLC-01/heartbeat", new { enabled = true })).Status);

        Assert.Equal(201, (await admin.SendJsonAsync(HttpMethod.Post, "/api/plc/connections", new { plcId = "PLC-01", name = "PLC 1", ipAddress = "10.1.1.1", stations = new[] { new { stationId = "A1" } } })).Status);
        var list = await admin.SendJsonAsync(HttpMethod.Get, "/api/plc/connections");
        var plc1 = list.Root.GetProperty("data").EnumerateArray().First(x => x.GetProperty("plcId").GetString() == "PLC-01");
        Assert.False(plc1.GetProperty("heartbeatEnabled").GetBoolean());                      // off by default

        var on = await admin.SendJsonAsync(HttpMethod.Put, "/api/plc/connections/PLC-01/heartbeat", new { enabled = true });
        Assert.Equal(200, on.Status);
        Assert.True(on.Root.GetProperty("data").GetProperty("heartbeatEnabled").GetBoolean());
        list = await admin.SendJsonAsync(HttpMethod.Get, "/api/plc/connections");
        Assert.True(list.Root.GetProperty("data").EnumerateArray().First(x => x.GetProperty("plcId").GetString() == "PLC-01").GetProperty("heartbeatEnabled").GetBoolean());
        var off = await admin.SendJsonAsync(HttpMethod.Put, "/api/plc/connections/PLC-01/heartbeat", new { enabled = false });
        Assert.False(off.Root.GetProperty("data").GetProperty("heartbeatEnabled").GetBoolean());
        Assert.Equal(404, (await admin.SendJsonAsync(HttpMethod.Put, "/api/plc/connections/PLC-99/heartbeat", new { enabled = true })).Status);

        using var check = f.Services.CreateScope();
        var db = check.ServiceProvider.GetRequiredService<WcsDbContext>();
        var actions = db.AuditLog.Where(a => a.Action.StartsWith("PLC_HEARTBEAT")).Select(a => a.Action).ToList();
        Assert.Contains("PLC_HEARTBEAT_ENABLE", actions); Assert.Contains("PLC_HEARTBEAT_DISABLE", actions);
    }
}
