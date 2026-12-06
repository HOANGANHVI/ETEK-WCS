using WCS.Application.Plc;
using WCS.Application.Services;
using WCS.Infrastructure.Plc.Mc;
using WCS.Domain.Plc;
using WCS.Infrastructure.Simulation;

namespace WCS.Tests.Plc;

/// <summary>CR-136: the HeartBit of a PLC (a PLC-level signal of the IO map): toggled every second by the worker, only when the Admin switch is on and every write lock is open. Mock PLC; nothing real.</summary>
public class Cr136HeartbeatTests
{
    private static readonly McRoute Route = new(0, 0xFF, 0x03FF, 0);

    private static PlcWorker Worker(MelsecMcMockServer plc, PlcRuntimeMode mode, PlcHeartbeatSetting hb, string? plcToWcsAddress = null)
    {
        var points = new List<PointInfo>
        {
            new(new IoPointRef(Guid.NewGuid(), "PLC-01", "A1", "PLC_MissionRequest", PlcSignalDirection.PlcToSoftware, PlcDataType.Int, plcToWcsAddress ?? "D1500", null, null, false, "Status", true), 1, IoConfigStatus.Configured),
        };
        var handler = new StationIoHandler("PLC-01", "A1", points);
        var opts = new PlcRuntimeOptions { Mode = mode, AllowLiveConnection = true, ReconnectInitialDelayMs = 40, ReconnectMaxDelayMs = 160, Write = { Enabled = true } };
        var cfg = new PlcEndpointConfig("PLC-01", "127.0.0.1", plc.Port, "McProtocol3EBinaryTcp", 0, 0xFF, 0x03FF, 0, 0x0010, 300, 25, 5000, 300, 300);
        return new PlcWorker("PLC-01", "PLC-01", mode, opts, cfg, true, null, [handler], new McTestFactory(), new FakeEvents(), new SystemClock(), hb);
    }

    private static async Task<bool> WaitFor(Func<bool> condition, int ms = 6000)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < ms) { if (condition()) return true; await Task.Delay(40); }
        return condition();
    }

    [Fact]
    public async Task The_HeartBit_is_toggled_every_second_at_the_IO_map_address_only_while_the_switch_is_on()
    {
        await using var plc = new MelsecMcMockServer { ExpectedRoute = Route }; plc.Start();
        await using var w = Worker(plc, PlcRuntimeMode.RealReadWrite, new PlcHeartbeatSetting(false, "M9200"));
        w.Start();
        Assert.True(await WaitFor(() => w.Status(true).State == "Connected"));
        await Task.Delay(1500);
        Assert.Equal("Off", w.Status(true).Heartbeat!.State);
        Assert.Equal(0, w.Status(true).Heartbeat!.Writes);                                         // the switch is off: nothing is written

        w.SetHeartbeatEnabled(true);                                                               // takes effect at once, no reconnect
        Assert.True(await WaitFor(() => w.Status(true).Heartbeat!.Writes >= 3, 8000), "the bit is not toggled");
        var hb = w.Status(true).Heartbeat!;
        Assert.Equal(("Running", "M9200"), (hb.State, hb.Address));
        Assert.Equal(hb.Value, plc.GetBit(9200));                                                  // the PLC holds what WCS wrote last
        var seen = new HashSet<bool>(); var until = DateTime.UtcNow.AddSeconds(4);
        while (DateTime.UtcNow < until) { seen.Add(plc.GetBit(9200)); await Task.Delay(100); }
        Assert.Equal(2, seen.Count);                                                               // it really goes on and off

        w.SetHeartbeatEnabled(false);
        await Task.Delay(300); var n = w.Status(true).Heartbeat!.Writes; await Task.Delay(1500);
        Assert.Equal(n, w.Status(true).Heartbeat!.Writes);                                         // switched off: no more writes
        Assert.Equal("Off", w.Status(true).Heartbeat!.State);
    }

    [Fact]
    public async Task CR137_the_Admin_switch_alone_is_enough_even_in_the_read_only_mode()
    {
        await using var plc = new MelsecMcMockServer { ExpectedRoute = Route }; plc.Start();
        await using var w = Worker(plc, PlcRuntimeMode.RealReadOnly, new PlcHeartbeatSetting(true, "M9200"));
        w.Start();
        Assert.True(await WaitFor(() => w.Status(true).Heartbeat!.Writes >= 2, 8000));
        Assert.Equal("Running", w.Status(true).Heartbeat!.State);
        Assert.Equal(PlcRuntimeMode.RealReadOnly.ToString(), w.Status(true).Mode);   // the station points are still never written in this mode
    }

    [Fact]
    public async Task A_HeartBit_address_that_a_PLC_to_WCS_point_uses_is_never_written_and_a_missing_address_blocks()
    {
        await using (var plc = new MelsecMcMockServer { ExpectedRoute = Route })
        {
            plc.Start();
            await using var w = Worker(plc, PlcRuntimeMode.RealReadWrite, new PlcHeartbeatSetting(true, "M9200"), plcToWcsAddress: "M9200");
            w.Start();
            Assert.True(await WaitFor(() => w.Status(true).Heartbeat!.State == "Blocked"));
            Assert.Contains("WRITE_INPUT_REGISTER", w.Status(true).Heartbeat!.Reason);
            Assert.Equal(0, w.Status(true).Heartbeat!.Writes);
        }
        await using (var plc = new MelsecMcMockServer { ExpectedRoute = Route })
        {
            plc.Start();
            await using var w = Worker(plc, PlcRuntimeMode.RealReadWrite, new PlcHeartbeatSetting(true, null));
            w.Start();
            Assert.True(await WaitFor(() => w.Status(true).Heartbeat!.State == "Blocked"));
            Assert.Contains("NO_ADDRESS", w.Status(true).Heartbeat!.Reason);
        }
    }
}
