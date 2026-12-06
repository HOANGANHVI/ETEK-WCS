using WCS.Domain.Plc;
using WCS.Application.Abstractions;
using WCS.Application.Common;
using WCS.Application.Plc;
using WCS.Domain.Common;
using WCS.Domain.Routing;

namespace WCS.Application.Routing;

/// <summary>
/// CR-077: the signal-level PLC simulation of the IO map of 22/11/2026. SIMULATOR ONLY: values live in memory, nothing is read from or written to a PLC, and a physical PLC signal is not processed
/// by this code. The handshake rules below the map itself does not state (project owner, 2026-11-29, NOT confirmed by the PLC engineer):
/// both PLC stations of a leg hand shake; the AMR goes on and the inventory changes only after PLC_MissionCompleted = 2; a new request is counted only after PLC_MissionRequest was 0;
/// an answer counts only when it is sent after WCS started waiting for it; nothing times out into success; WCS puts its register back to 0 when a handshake is closed.
/// </summary>
public static class PlcSignalNames
{
    public const string MissionRequest = "PLC_MissionRequest";
    public const string Ready = "PLC_ReaddyTranfer";          // spelled as in the IO map
    public const string MissionCompleted = "PLC_MissionCompleted";
    public const string RequestTransfer = "AGV_RequestTranfer";
    public const string TransferCompleted = "AGV_TranferCompleted";
    public const string Feedback = "Mission_Feedback";

    /// <summary>Orders created from a simulated signal. Their AMR waits for the handshake at every PLC station; every other order is unchanged.</summary>
    public const string RequestKeyPrefix = "PLCSIG:";
    public const string Actor = "PLC-SIMULATION";

    /// <summary>Request values of AGV_RequestTranfer and completion values of AGV_TranferCompleted (one shared register, D16n0).</summary>
    public const int RequestPick = 1, RequestDrop = 4, PickDone = 3, DropDone = 6;

    /// <summary>The values the IO map defines for a PLC → WCS signal; NULL = not one of the handshake signals.</summary>
    public static IReadOnlyList<int>? AllowedValues(string signal) => signal switch
    {
        MissionRequest or Ready => [0, 1, 2, 10],
        MissionCompleted => [0, 1, 2],
        _ => null,
    };
}

public enum HandshakeStage { StationBusy = 0, WaitingReady = 1, Transferring = 2, Leaving = 3, WaitingCompleted = 4, Completed = 5, Failed = 6 }

/// <summary>One handshake of one leg at one station (Pick at the source or Drop at the destination).</summary>
public sealed record HandshakeSession(Guid LegId, Guid OrderId, string RequestKey, string Station, bool Drop, HandshakeStage Stage, DateTimeOffset Since, string? Problem = null);

/// <param name="Direction">PlcToWcs or WcsToPlc.</param>
/// <param name="Result">Accepted, Rejected, Duplicate, Ignored, Written or Waiting.</param>
public sealed record SignalEntry(long Id, DateTimeOffset At, string Station, string Signal, string Value, string Direction, string Result, string Code, string Detail,
    string? Expected = null, Guid? OrderId = null, string? RequestId = null, string? Step = null);

/// <summary>In memory, like the rest of the PLC simulation: a restart forgets values, history and open handshakes (audit and order events stay in the database).</summary>
public sealed class PlcHandshakeState
{
    private const int Kept = 500;
    private readonly object _gate = new();
    private readonly Dictionary<(Guid Leg, bool Drop), HandshakeSession> _sessions = [];
    private readonly Dictionary<string, int> _registers = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Guid> _requests = new(StringComparer.OrdinalIgnoreCase);
    private readonly LinkedList<SignalEntry> _history = new();
    private long _next;

    public HandshakeSession? Get(Guid leg, bool drop) { lock (_gate) return _sessions.GetValueOrDefault((leg, drop)); }
    public HandshakeSession? At(string station) { lock (_gate) return _sessions.Values.FirstOrDefault(s => string.Equals(s.Station, station, StringComparison.OrdinalIgnoreCase)); }
    public IReadOnlyList<HandshakeSession> Sessions() { lock (_gate) return _sessions.Values.OrderBy(s => s.Since).ToList(); }
    /// <summary>Adds the session unless the station already serves another leg.</summary>
    public bool TryOpen(HandshakeSession s)
    {
        lock (_gate)
        {
            if (_sessions.Values.Any(x => string.Equals(x.Station, s.Station, StringComparison.OrdinalIgnoreCase))) return false;
            _sessions[(s.LegId, s.Drop)] = s; return true;
        }
    }
    /// <summary>Moves a session from one stage to another; false when it is not in the expected stage (a value is used once).</summary>
    public bool Move(Guid leg, bool drop, HandshakeStage from, HandshakeStage to, DateTimeOffset at, string? problem = null)
    {
        lock (_gate)
        {
            if (!_sessions.TryGetValue((leg, drop), out var s) || s.Stage != from) return false;
            _sessions[(leg, drop)] = s with { Stage = to, Since = at, Problem = problem }; return true;
        }
    }
    public HandshakeSession? Remove(Guid leg, bool drop) { lock (_gate) return _sessions.Remove((leg, drop), out var s) ? s : null; }

    public int Register(string station) { lock (_gate) return _registers.GetValueOrDefault(station); }
    public void SetRegister(string station, int value) { lock (_gate) _registers[station] = value; }

    public Guid? Request(string station) { lock (_gate) return _requests.TryGetValue(station, out var id) ? id : null; }
    public IReadOnlyDictionary<string, Guid> Requests() { lock (_gate) return new Dictionary<string, Guid>(_requests, StringComparer.OrdinalIgnoreCase); }
    public void SetRequest(string station, Guid order) { lock (_gate) _requests[station] = order; }

    public SignalEntry Add(SignalEntry e)
    {
        lock (_gate)
        {
            var stored = e with { Id = ++_next };
            _history.AddFirst(stored);
            while (_history.Count > Kept) _history.RemoveLast();
            return stored;
        }
    }
    public IReadOnlyList<SignalEntry> History(int take) { lock (_gate) return _history.Take(take).ToList(); }
    /// <summary>The AMR simulation was switched off or a leg ended: its handshake no longer exists.</summary>
    public void Clear() { lock (_gate) { _sessions.Clear(); _registers.Clear(); } }
}

/// <summary>Whether the simulated AMRs are running: without them nothing would drive to a station and no handshake could start.</summary>
public interface IAmrSimulationStatus { bool Enabled { get; } }

public sealed class PlcSignalHandshake(PlcHandshakeState state, IUnitOfWork uow, IRoutingRepository routing, ILocationRepository locations, IRackRepository racks, IRouteEngine engine,
    IStationEngineRouter engines, IExecutionModeGate modeGate, IAmrSimulationStatus amr, IClock clock, IPlcEvents plcEvents, RcsPlanHandshake planned, RcsPlanService plans, PlcSimulationState simulation)
{
    public static bool Applies(string requestKey) => requestKey.StartsWith(PlcSignalNames.RequestKeyPrefix, StringComparison.Ordinal);
    private static string Op(bool drop) => drop ? "Drop" : "Pick";
    private static int ReadyValue(bool drop) => drop ? 2 : 1;

    private SignalEntry Log(string station, string signal, string value, bool fromPlc, string result, string code, string detail, string? expected = null, Guid? order = null, string? requestId = null, string? step = null)
    {
        // CR-080: the signal is also kept in the PLC log (SIMULATED), with the order it belongs to when that is known
        plcEvents.Log(result == "Rejected" ? PlcLogLevel.Warning : PlcLogLevel.Info, null, station, "SIM_SIGNAL", $"{(fromPlc ? "PLC -> WCS" : "WCS -> PLC")} {signal} = {value} ({result} {code}) [simulated]",
            WCS.Application.Logging.LogArgs.Of(("signal", signal), ("value", value), ("direction", fromPlc ? "PlcToWcs" : "WcsToPlc"), ("result", result), ("resultCode", code), ("orderId", order?.ToString()), ("requestId", requestId), ("step", step), ("simulated", true)));
        return state.Add(new SignalEntry(0, clock.UtcNow, station, signal, value, fromPlc ? "PlcToWcs" : "WcsToPlc", result, code, detail, expected, order, requestId, step));
    }

    private static string RequestIdOf(string requestKey) => requestKey[(requestKey.LastIndexOf(':') + 1)..];

    private Task EventAsync(Guid orderId, Guid legId, string kind, string detail, CancellationToken ct) => uow.ExecuteAsync(async t =>
    {
        if (await routing.GetOrderAsync(orderId, t) is not null) routing.Add(new RoutingEvent(orderId, legId, null, kind, detail, PlcSignalNames.Actor, clock.UtcNow));
        return 0;
    }, ct);

    // ------------------------------------------------------------------ the AMR side (called by the AMR simulation)

    /// <summary>The AMR of a signal order stands at a station before the door. NULL = the location has no PLC port: there is no handshake there.</summary>
    public async Task<HandshakeSession?> ArriveAsync(Guid legId, Guid orderId, string requestKey, string location, bool drop, CancellationToken ct = default)
    {
        if (state.Get(legId, drop) is { } known) return known;
        var port = await uow.ExecuteAsync(t => routing.FindPortByLocationAsync(location, t), ct);
        if (port is null) return null;
        var session = new HandshakeSession(legId, orderId, requestKey, port.Id, drop, HandshakeStage.WaitingReady, clock.UtcNow);
        if (!state.TryOpen(session)) return session with { Stage = HandshakeStage.StationBusy };
        var value = drop ? PlcSignalNames.RequestDrop : PlcSignalNames.RequestPick;
        state.SetRegister(port.Id, value);
        var step = $"{Op(drop)} 3-4";
        Log(port.Id, PlcSignalNames.RequestTransfer, value.ToString(), false, "Written", "REQUEST_TRANSFER", $"AMR before the door: {Op(drop)} requested", null, orderId, RequestIdOf(requestKey), step);
        Log(port.Id, PlcSignalNames.Ready, "-", true, "Waiting", "WAITING_FOR_PLC_SIGNAL", $"Waiting for {PlcSignalNames.Ready} = {ReadyValue(drop)}", ReadyValue(drop).ToString(), orderId, RequestIdOf(requestKey), step);
        await EventAsync(orderId, legId, "PLC_HANDSHAKE_WAITING", $"{port.Id} {Op(drop)}: {PlcSignalNames.RequestTransfer} = {value}; waiting for {PlcSignalNames.Ready} = {ReadyValue(drop)}", ct);
        return session;
    }

    /// <summary>The rack has been lifted or put down; the AMR drives out.</summary>
    public void Transferred(Guid legId, bool drop) => state.Move(legId, drop, HandshakeStage.Transferring, HandshakeStage.Leaving, clock.UtcNow);

    /// <summary>The AMR is out of the station: WCS writes "transfer completed" and waits for the PLC.</summary>
    public async Task LeftAsync(Guid legId, bool drop, CancellationToken ct = default)
    {
        if (!state.Move(legId, drop, HandshakeStage.Leaving, HandshakeStage.WaitingCompleted, clock.UtcNow) || state.Get(legId, drop) is not { } s) return;
        var value = drop ? PlcSignalNames.DropDone : PlcSignalNames.PickDone;
        state.SetRegister(s.Station, value);
        var step = $"{Op(drop)} 5-6";
        Log(s.Station, PlcSignalNames.TransferCompleted, value.ToString(), false, "Written", "TRANSFER_COMPLETED", $"AMR left the station: {Op(drop)} completed", null, s.OrderId, RequestIdOf(s.RequestKey), step);
        Log(s.Station, PlcSignalNames.MissionCompleted, "-", true, "Waiting", "WAITING_FOR_PLC_SIGNAL", $"Waiting for {PlcSignalNames.MissionCompleted} = 2", "2", s.OrderId, RequestIdOf(s.RequestKey), step);
        await EventAsync(s.OrderId, legId, "PLC_HANDSHAKE_WAITING", $"{s.Station} {Op(drop)}: {PlcSignalNames.TransferCompleted} = {value}; waiting for {PlcSignalNames.MissionCompleted} = 2", ct);
    }

    /// <summary>WCS has recorded the hand-over (or an operator did): the register goes back to 0.</summary>
    public void Close(Guid legId, bool drop)
    {
        if (state.Remove(legId, drop) is not { } s) return;
        state.SetRegister(s.Station, 0);
        Log(s.Station, PlcSignalNames.RequestTransfer, "0", false, "Written", "REGISTER_RESET", "Handshake closed: register back to 0 (simulator rule, not confirmed)", null, s.OrderId, RequestIdOf(s.RequestKey), $"{Op(drop)} end");
    }

    public void Forget(Guid legId) { Close(legId, false); Close(legId, true); }

    // ------------------------------------------------------------------ the PLC side (a simulated signal was sent)

    /// <summary>Processes one PLC → WCS value as it arrives. NULL = not a handshake signal (nothing is derived from it).</summary>
    public async Task<SignalEntry?> ReceiveAsync(string station, string plcId, string location, string signal, string? previous, string value, CancellationToken ct = default)
    {
        if (PlcSignalNames.AllowedValues(signal) is not { } allowed) return null;
        var expectedText = string.Join(" / ", allowed);
        if (!int.TryParse(value, out var v) || !allowed.Contains(v))
            return Log(station, signal, value, true, "Rejected", "INVALID_VALUE", $"{value} is not a value of {signal} in the IO map; nothing is done", expectedText);
        if (signal == PlcSignalNames.MissionRequest) return await RequestAsync(station, plcId, location, previous, v, ct);
        // CR-083: a station where a planned Real leg waits is answered by the plan
        return await planned.OnSignalAsync(station, location, signal, v, ct) ?? await AnswerAsync(station, signal, v, ct);
    }

    private const string ReceiveRecorded = "RECEIVE_REQUEST_RECORDED";

    /// <summary>Orders created from a PHYSICAL PLC request (CR-086). The simulated AMR handshake does not apply to them.</summary>
    public const string RealRequestKeyPrefix = "PLCREAL:";
    /// <summary>CR-101: the station already has an unfinished order; the request is dropped, never retried.</summary>
    public const string StationRequestOpen = "STATION_REQUEST_OPEN";
    /// <summary>CR-131: the station asks for the OTHER kind of move while its own order is not finished (1 = a rack leaves, 2 = it wants one). The request is kept and tried again each cycle until that order ends.</summary>
    public const string StationRequestDeferred = "STATION_REQUEST_DEFERRED";

    /// <summary>
    /// CR-132: the part of an order that belongs to the station is over: the rack of a pickup request (1) was taken from it, the rack of a delivery request (2) was put down at it. From then on the station
    /// may ask again; the order itself may still run (the rack is on its way to the far station). An order that has not reached the station yet is not over for it.
    /// </summary>
    private static bool StationPartOver(TransportOrder order, string location, int kind) => order.Legs.Any(l => kind == 1
        ? string.Equals(l.SourceLocationCode, location, StringComparison.OrdinalIgnoreCase) && l.PickConfirmedAt is not null
        : string.Equals(l.DestinationLocationCode, location, StringComparison.OrdinalIgnoreCase) && l.DropConfirmedAt is not null);

    internal static int KindOf(string requestKey) => requestKey.LastIndexOf('-') is var i and >= 0 && int.TryParse(requestKey[(i + 1)..], out var kind) && kind is 1 or 2 ? kind : 0;

    /// <summary>CR-131: a request key of a physical PLC ends with "-value" (see requestId). Not readable = treated as the same kind, so the request is dropped as before.</summary>
    private static bool SameKind(string requestKey, int value) => !(requestKey.LastIndexOf('-') is var i and >= 0 && int.TryParse(requestKey[(i + 1)..], out var kind) && kind is 1 or 2 && kind != value);

    private async Task<bool> IsDestinationOfSomeProcessAsync(string location, CancellationToken ct)
    {
        foreach (var p in (await routing.ListProcessesAsync(ct)).Where(p => p.Enabled && !p.ReviewBlocked))
            if (await routing.GetPublishedVersionAsync(p.Id, ct) is { } v && await routing.GetVersionAsync(v.Id, ct) is { } full
                && full.Steps.Any(s => s.DestinationMode == DestinationMode.Candidates && s.Candidates.Any(c => c.Role == CandidateRole.Destination && string.Equals(c.LocationCode, location, StringComparison.OrdinalIgnoreCase))))
                return true;
        return false;
    }

    /// <summary>CR-086: a request read from the physical PLC. Only processes whose RCS plan uses the physical PLC answer it. The request key carries the time of the change, so one signal makes one order.</summary>
    public Task<SignalEntry> RealRequestAsync(string station, string plcId, string location, int value, DateTimeOffset changedAt, CancellationToken ct = default) =>
        RequestAsync(station, plcId, location, null, value, ct, changedAt);

    private async Task<SignalEntry> RequestAsync(string station, string plcId, string location, string? previous, int value, CancellationToken ct, DateTimeOffset? real_ = null)
    {
        var physical = real_ is not null;
        const string signal = PlcSignalNames.MissionRequest;
        SignalEntry Reject(string code, string detail, string result = "Rejected") => physical
            ? new SignalEntry(0, clock.UtcNow, station, signal, value.ToString(), "PlcToWcs", result, code, detail, null, null, null, "Request 1")
            : Log(station, signal, value.ToString(), true, result, code, detail, null, state.Request(station), null, "Request 1");
        if (value == 0) return Log(station, signal, "0", true, "Accepted", "REQUEST_RESET", "The request signal is back to 0; a new request can be counted. Nothing running is cancelled", null, state.Request(station), null, "Request 1");
        if (value == 10) return Reject("PLC_ERROR_NOT_DEFINED", "The PLC reports an error (10). No approved handling exists: nothing is created or changed");
        if (value is not (1 or 2)) return Reject("WRONG_VALUE", $"{signal} = {value} is not a request");
        if (previous is not (null or "" or "0")) return Reject("REQUEST_NOT_RESET", $"{signal} was {previous}: set it to 0 before a new request (one request per change from 0)", "Duplicate");
        var type = value == 1 ? RequestType.PickupRequest : RequestType.DeliveryRequest;
        var check = await uow.ExecuteAsync<(string? Code, string Detail, BusinessProcess? Process)>(async t =>
        {
            var real = await modeGate.ModeForNewWorkAsync(t) == Domain.Rcs.ExecutionMode.Real;
            if (engines.EngineFor(station) is StationEngine.Task or StationEngine.Invalid) return (StationEngineCodes.IsTask, $"Station {station} is not assigned to the transport order engine", null);
            if (await locations.GetByCodeAsync(location, t) is { Enabled: false })   // CR-097: a switched-off station asks for nothing; the request is taken when it is switched on again
                return ("LOCATION_DISABLED", $"{location} is switched off: its request is not taken", null);
            if (!physical && state.Request(station) is { } open && await routing.GetOrderAsync(open, t) is { IsTerminal: false } running)
                return ("STATION_REQUEST_OPEN", $"The request {running.RequestKey} of this station is not finished", null);
            // CR-101: one unfinished order per physical station. It is asked first, so a station busy with its OWN order is not retried later as "port busy"
            // CR-132 (project owner): a station does not wait for WCS to finish the order before it asks again. Only an order whose part at the station is not over holds the new request
            var own = physical ? (await routing.ListOpenOrdersByKeyPrefixAsync($"{RealRequestKeyPrefix}{plcId}:{station}:", t)).FirstOrDefault(o => KindOf(o.RequestKey) is var k && (k == 0 || !StationPartOver(o, location, k))) : null;
            if (own is null && (!physical && state.At(station) is not null || await routing.GetActiveTransactionForPortAsync(station, t) is not null)) return ("PORT_BUSY", $"Station {station} is serving another task", null);
            var found = (await routing.FindPublishedAsync(type, null, location, t)).Where(x => !x.Process.ReviewBlocked).ToList();
            if (physical || real)
            {   // CR-086 / CR-087: in the Real mode a signal only concerns the processes whose RCS plan listens to its source (the physical PLC, or the simulation)
                var mine = new List<(BusinessProcess Process, BusinessProcessVersion Version)>();
                foreach (var x in found)
                    if (await plans.EnabledAsync(x.Process.Code, t) is { } p && (physical ? p.RealPlc != RealPlcModes.Off : p.AllowSimulatedPlcInReal)) mine.Add(x);
                found = mine;
            }
            if (found.Count == 0 && type == RequestType.DeliveryRequest && await IsDestinationOfSomeProcessAsync(location, t))
            {   // CR-079: no process fetches a rack for this station; its signal is recorded as a request to receive one
                var station_ = await locations.GetByCodeAsync(location, t);
                if (station_ is null) return ("LOCATION_NOT_FOUND", $"Location {location} not found", null);
                if (!(real && station_.RequiresPlcPermission) && await racks.CountAtLocationAsync(station_.Id, t) > 0) return ("STATION_OCCUPIED", $"A delivery is requested, but a rack is recorded at {location}", null);
                if (await routing.FindOpenReceiveRequestAsync(location, t) is not null) return ("RECEIVE_REQUEST_OPEN", $"{location} already asks to receive a rack", null);
                routing.Add(new StationReceiveRequest(location, PlcSignalNames.Actor, clock.UtcNow));
                return (ReceiveRecorded, $"{location} asks to receive a rack: recorded; a transport order may bring one. No rack is fetched for it", null);
            }
            if (found.Count == 0 && physical) return ("PROCESS_NOT_FOUND", $"No process with a physical PLC plan answers a {type} at {location}", null);
            if (found.Count == 0) return real ? (SimulationCodes.RealMode, SimulationCodes.RealModeMessage, null) : ("PROCESS_NOT_FOUND", $"No published process answers a {type} at {location}", null);
            if (found.Count > 1) return ("PROCESS_AMBIGUOUS", $"More than one published process answers a {type} at {location}: {string.Join(", ", found.Select(x => x.Process.Code))}", null);
            if (!physical && real)
            {   // CR-083: a simulated signal reaches the real RCS only for a process whose plan allows it (filtered above), with the confirmation given when the simulation was switched on
                if (!simulation.RealAmrConfirmed) return ("SIMULATION_NOT_CONFIRMED_FOR_REAL", "Switch the PLC simulation on again and confirm that its signals may move real AMRs", null);
                return (null, "", found[0].Process);
            }
            if (!physical && !amr.Enabled) return ("AMR_SIMULATION_OFF", "Start the AMR simulation first: without it no AMR drives to the station", null);   // a recorded receive request (above) needs none
            if (own is not null)
                return SameKind(own.RequestKey, value)
                    ? (StationRequestOpen, $"The order {own.RequestKey} of this station is not finished: no further order is created", null)
                    : (StationRequestDeferred, $"The order {own.RequestKey} of this station is not finished: this request of the other kind waits for it", null);   // CR-131
            var process = found[0].Process;
            var at = await locations.GetByCodeAsync(location, t);
            if (at is null) return ("LOCATION_NOT_FOUND", $"Location {location} not found", null);
            var controlled = !(real && at.RequiresPlcPermission);   // CR-089
            if (controlled && type == RequestType.PickupRequest && await racks.FindUnreservedAsync(at.Id, process.RackKind == RackKind.Full ? RackStatus.Full : RackStatus.Empty, t) is null)
                return ("RACK_NOT_AT_STATION", $"{process.Code} picks a {process.RackKind} rack, and no free {process.RackKind} rack is recorded at {location}", null);
            if (controlled && type == RequestType.DeliveryRequest && await racks.CountAtLocationAsync(at.Id, t) > 0)
                return ("STATION_OCCUPIED", $"A delivery is requested, but a rack is recorded at {location}", null);
            return (null, "", process);
        }, ct);
        if (check.Code == ReceiveRecorded) return Log(station, signal, value.ToString(), true, "Accepted", check.Code, check.Detail, null, null, null, "Request 1");
        if (check.Code is not null) return Reject(check.Code, check.Detail);

        var requestId = physical ? $"{real_!.Value.UtcDateTime:yyyyMMddHHmmssfff}-{value}" : $"SIM-{station}-{clock.UtcNow:yyyyMMddHHmmssfff}";   // internal id of the simulator: the IO map has no request id signal
        try
        {
            var started = await engine.StartAsync(new StartOrderCommand($"{(physical ? RealRequestKeyPrefix : PlcSignalNames.RequestKeyPrefix)}{plcId}:{station}:{requestId}", location, type, check.Process!.RackKind, check.Process.Code, physical ? RcsPlanHandshake.RealActor : PlcSignalNames.Actor, SimulationOnly: !physical), ct);
            if (!physical) state.SetRequest(station, started.Order.Id);
            return Log(station, signal, value.ToString(), true, "Accepted", "REQUEST_ACCEPTED", $"{Op(value == 2)} request: transport order of {check.Process.Code} created ({started.Order.State}{(started.Order.StateReason is { Length: > 0 } why ? $": {why}" : "")})",
                null, started.Order.Id, requestId, "Request 1");
        }
        catch (AppException e) { return Reject(e.Code, e.Message); }
    }

    private async Task<SignalEntry> AnswerAsync(string station, string signal, int value, CancellationToken ct)
    {
        var session = state.At(station);
        if (value == 0) return Log(station, signal, "0", true, "Ignored", "SIGNAL_OFF", "Signal back to 0; no step depends on it", null, session?.OrderId, null, null);
        var waiting = signal == PlcSignalNames.Ready ? HandshakeStage.WaitingReady : HandshakeStage.WaitingCompleted;
        if (session is null || session.Stage != waiting)
            return Log(station, signal, value.ToString(), true, "Rejected", "SIGNAL_NOT_EXPECTED", session is null ? "No task at this station is waiting for a signal" : $"WCS is in step {session.Stage} and does not wait for {signal}", null, session?.OrderId, null, session?.Stage.ToString());
        var expected = signal == PlcSignalNames.Ready ? ReadyValue(session.Drop) : 2;
        var requestId = RequestIdOf(session.RequestKey);
        var step = $"{Op(session.Drop)} {(signal == PlcSignalNames.Ready ? 4 : 6)}";

        if (signal == PlcSignalNames.MissionCompleted && value == 1)
        {   // OW-4: failure. Nothing is moved in the inventory; the station transaction needs an Admin
            if (!state.Move(session.LegId, session.Drop, waiting, HandshakeStage.Failed, clock.UtcNow, "PLC reports failure (1)"))
                return Log(station, signal, "1", true, "Rejected", "SIGNAL_NOT_EXPECTED", "The step is already over", null, session.OrderId, requestId, step);
            await uow.ExecuteAsync(async t =>
            {
                if (await routing.GetActiveTransactionForPortAsync(station, t) is { } tx && tx.LegId == session.LegId) tx.RequireReconciliation("PLC_MISSION_FAILED", clock.UtcNow);
                return 0;
            }, ct);
            await EventAsync(session.OrderId, session.LegId, "PLC_MISSION_FAILED", $"{station} {Op(session.Drop)}: {signal} = 1; inventory not updated, the AMR waits, an Admin has to reconcile", ct);
            return Log(station, signal, "1", true, "Accepted", "MISSION_FAILED", "The PLC reports failure: handshake stopped, inventory unchanged, an Admin has to reconcile", "2", session.OrderId, requestId, step);
        }
        if (value != expected)
        {
            await EventAsync(session.OrderId, session.LegId, "PLC_SIGNAL_REJECTED", $"{station}: {signal} = {value}, expected {expected}", ct);
            return Log(station, signal, value.ToString(), true, "Rejected", value == 10 ? "PLC_ERROR_NOT_DEFINED" : "WRONG_VALUE", $"{signal} = {value} received, {expected} expected: WCS keeps waiting", expected.ToString(), session.OrderId, requestId, step);
        }
        var next = signal == PlcSignalNames.Ready ? HandshakeStage.Transferring : HandshakeStage.Completed;
        if (!state.Move(session.LegId, session.Drop, waiting, next, clock.UtcNow))
            return Log(station, signal, value.ToString(), true, "Duplicate", "ALREADY_RECEIVED", "This step already received its signal", null, session.OrderId, requestId, step);
        await EventAsync(session.OrderId, session.LegId, "PLC_SIGNAL_ACCEPTED", $"{station}: {signal} = {value}", ct);
        return Log(station, signal, value.ToString(), true, "Accepted", "STEP_CONFIRMED", signal == PlcSignalNames.Ready ? $"The AMR may enter and {Op(session.Drop).ToLowerInvariant()}" : "Mission completed: WCS records the hand-over", expected.ToString(), session.OrderId, requestId, step);
    }
}
