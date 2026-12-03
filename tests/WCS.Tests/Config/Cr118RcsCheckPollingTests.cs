using Microsoft.Extensions.Options;
using WCS.Application.Config;
using WCS.Application.Fleet;
using WCS.Domain.Common;
using WCS.Domain.Fleet;
using WCS.Tests.Support;

namespace WCS.Tests.Config;

/// <summary>
/// CR-118: the RCS connection check reads the evidence of the queryAgvStatus polling. A fresh answer = OK (protocol and authentication confirmed by the polling);
/// polling that runs without a fresh answer = failed; no real polling (simulated fleet, or not running) = the plain TCP result as before. Nothing is sent to the RCS.
/// </summary>
public class Cr118RcsCheckPollingTests
{
    private static readonly ProbeResult TcpOpen = new(ConnectionTestOutcome.Success, "TcpReachability", "[RCS_TCP_OPEN] Cổng TCP đang mở.", null, 3);

    private sealed class FleetQuery(FleetSource source) : IRcsFleetQuery
    {
        public FleetSource Source => source;
        public int Calls { get; private set; }
        public Task<RcsFleetResult> QueryAsync(CancellationToken ct = default) { Calls++; throw new InvalidOperationException("the check must not query the RCS"); }
    }

    private sealed class FleetRepo(RcsFleetState? real) : IRcsFleetRepository
    {
        public Task<RcsFleetState?> GetStateAsync(FleetSource source, CancellationToken ct = default) => Task.FromResult(source == FleetSource.Real ? real : null);
        public void AddState(RcsFleetState state) => throw new NotSupportedException();
        public Task<IReadOnlyList<RcsAmrSnapshot>> ListAsync(FleetSource source, CancellationToken ct = default) => throw new NotSupportedException();
        public void Add(RcsAmrSnapshot snapshot) => throw new NotSupportedException();
    }

    private static async Task<(ConnectionTestResult Result, FleetQuery Query)> CheckAsync(FleetSource source, Func<DateTimeOffset, RcsFleetState?> state, ProbeResult? probe = null)
    {
        var clock = new TestClock();
        var query = new FleetQuery(source);
        var svc = new ConnectionConfigService(new FakeUnitOfWork(), new FakeConnectionRepo(), new FakeProtector(), new RecordingProbe(probe ?? TcpOpen), clock,
            new ListLogger<ConnectionConfigService>(), query, new FleetRepo(state(clock.UtcNow)), Options.Create(new RcsFleetOptions { IntervalSeconds = 5 }));
        await svc.UpdateRcsAsync(new UpdateRcsCommand(true, new("RCS", "rcs.example.test", 8182, null, ConnectionOptions.AuthNone, null, 5000), null, false, null, false, "tester"));
        return (await svc.TestAsync(ConnectionKind.Rcs), query);
    }

    [Fact]
    public async Task A_fresh_polling_answer_makes_the_check_OK()
    {
        var (r, q) = await CheckAsync(FleetSource.Real, now => { var s = new RcsFleetState(FleetSource.Real); s.Succeeded(now.AddSeconds(-4), 3, 20); return s; });
        Assert.Equal(ConnectionTestOutcome.Success, r.Outcome);
        Assert.StartsWith("[RCS_API_OK] queryAgvStatus ", r.Message);
        Assert.EndsWith("· 3 AMR", r.Message);
        Assert.Equal(0, q.Calls);
    }

    [Fact]
    public async Task Polling_without_a_fresh_answer_makes_the_check_fail()
    {
        var (r, q) = await CheckAsync(FleetSource.Real, now =>
        {
            var s = new RcsFleetState(FleetSource.Real);
            for (var i = 0; i < 3; i++) s.Failed(now.AddSeconds(-2), "RCS_TIMEOUT", "timeout", 5000);
            return s;
        });
        Assert.Equal(ConnectionTestOutcome.Failed, r.Outcome);
        Assert.Equal("[RCS_API_NOT_ANSWERING] RCS_TIMEOUT ×3", r.Message);
        Assert.Equal("RCS_TIMEOUT", r.Error);
        Assert.Equal(0, q.Calls);
    }

    [Fact]
    public async Task An_old_success_does_not_count_while_the_polling_fails()
    {
        var (r, _) = await CheckAsync(FleetSource.Real, now =>
        {
            var s = new RcsFleetState(FleetSource.Real);
            s.Succeeded(now.AddMinutes(-30), 2, 20);
            s.Failed(now.AddSeconds(-1), "RCS_HTTP_ERROR", null, 10);
            return s;
        });
        Assert.Equal(ConnectionTestOutcome.Failed, r.Outcome);
        Assert.StartsWith("[RCS_API_NOT_ANSWERING] RCS_HTTP_ERROR ×1 · ", r.Message);
    }

    [Fact]
    public async Task Without_real_polling_the_plain_TCP_result_stays()
    {
        var (simulated, _) = await CheckAsync(FleetSource.Simulator, now => { var s = new RcsFleetState(FleetSource.Real); s.Succeeded(now, 3, 20); return s; });
        Assert.Equal(TcpOpen.Message, simulated.Message);
        var (stopped, _) = await CheckAsync(FleetSource.Real, now => { var s = new RcsFleetState(FleetSource.Real); s.Failed(now.AddMinutes(-10), "RCS_TIMEOUT", null, 5000); return s; });
        Assert.Equal(TcpOpen.Message, stopped.Message);
        Assert.Equal(ConnectionTestOutcome.Success, stopped.Outcome);
        var (none, _) = await CheckAsync(FleetSource.Real, _ => null);
        Assert.Equal(TcpOpen.Message, none.Message);
    }

    [Fact]
    public async Task A_closed_port_is_reported_as_before()
    {
        var closed = new ProbeResult(ConnectionTestOutcome.Failed, "TcpReachability", "[TCP_UNREACHABLE] Không mở được cổng TCP.", "ConnectionRefused", 1);
        var (r, _) = await CheckAsync(FleetSource.Real, now => { var s = new RcsFleetState(FleetSource.Real); s.Succeeded(now, 3, 20); return s; }, closed);
        Assert.Equal(ConnectionTestOutcome.Failed, r.Outcome);
        Assert.Equal(closed.Message, r.Message);
    }
}
