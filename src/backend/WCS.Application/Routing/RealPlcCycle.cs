using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using WCS.Application.Abstractions;
using WCS.Application.Plc;
using WCS.Domain.Common;
using WCS.Domain.Plc;
using WCS.Domain.Rcs;
using WCS.Domain.Routing;

namespace WCS.Application.Routing;

/// <summary>
/// CR-086: one pass of the PHYSICAL PLC cycle of the processes whose RCS plan uses it (mode Shadow or Live). It runs only in the Real operating mode and only while the PLC simulation is OFF.
///  1. reads the three PLC → WCS signals of every station those plans name (the values the PLC workers polled, good quality only) and remembers when each changed;
///  2. a new PLC_MissionRequest (1 = a rack leaves the station, 2 = the station wants a rack) goes through the SAME request rules as the simulation (CR-077 / CR-079);
///  3. PLC_ReaddyTranfer and PLC_MissionCompleted are offered to the step that waits for them;
///  4. Mission_Feedback follows the order of the station: 0 no AMR yet, 1-3 the AMR (the plan's table), 10 error;
///  5. the saved WCS → PLC values are sent through the guarded PLC write path.
/// CR-107 (project owner, as the test app): the cycle of a station ends with AGV_ = 0 and Mission_Feedback = 0 written by WCS; a PLC error latches the station (0 / 10); a lost request pauses the step;
/// without the last "left" callback the RCS task status 9 counts; waiting too long gives a warning; in the manual trigger mode a request waits for an operator.
/// </summary>
public sealed class RealPlcCycle(IUnitOfWork uow, IRcsPlanRepository repo, RcsPlanService plans, IRoutingRepository routing, IPlcRuntime runtime, PlcSignalHandshake requests, RcsPlanHandshake handshake,
    PlcSimulationState simulation, IExecutionModeGate mode, IClock clock, IPlcEvents events, ILegDispatcher dispatcher, IRouteEngine engine, LegAssignmentThrottle throttle, PlcActivationState activations, IOptions<RouteEngineOptions> options, ILogger<RealPlcCycle> logger)
{
    private static readonly string[] Inputs = [PlcSignalNames.MissionRequest, PlcSignalNames.Ready, PlcSignalNames.MissionCompleted];
    private static readonly TimeSpan RetryFailedWrite = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan AskForAmr = TimeSpan.FromSeconds(2);

    private sealed record Port(string Station, string PlcId, string Location, bool Shadow);

    public async Task RunOnceAsync(CancellationToken ct = default)
    {
        if (!runtime.Running || simulation.Active) return;
        var ports = await uow.ExecuteAsync(async t =>
        {
            if (await mode.ModeForNewWorkAsync(t) != ExecutionMode.Real) return [];
            var wanted = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);   // location -> shadow only
            foreach (var p in (await plans.EnabledPlansAsync(t)).Where(p => p.Plan.RealPlc != RealPlcModes.Off))
            {
                if (await routing.GetProcessByCodeAsync(p.ProcessCode, t) is not { Enabled: true } process) continue;
                var codes = process.TriggerLocationCodes.ToList();
                if (await routing.GetPublishedVersionAsync(process.Id, t) is { } v && await routing.GetVersionAsync(v.Id, t) is { } full)
                    codes.AddRange(full.Steps.SelectMany(s => s.Candidates.Select(c => c.LocationCode)));
                foreach (var code in codes) wanted[code] = wanted.GetValueOrDefault(code, true) && p.Plan.RealPlc == RealPlcModes.Shadow;
            }
            return (await routing.ListLinkedPortsAsync(t)).Where(x => x.LocationCode is not null && wanted.ContainsKey(x.LocationCode)).Select(x => new Port(x.Id, x.PlcId, x.LocationCode!, wanted[x.LocationCode!])).ToList();
        }, ct);

        foreach (var port in ports)
        {
            try { await ReadAsync(port, ct); }
            catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogError(ex, "The PLC cycle of station {Station} failed. {EventCode}", port.Station, "PLC_CYCLE_FAILED"); }
        }
        try { await WithdrawnAsync(ports, ct); }   // CR-108
        catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogWarning(ex, "The withdrawn requests could not be checked. {EventCode}", "REQUEST_WITHDRAW_CHECK_FAILED"); }
        try { await SweepAsync(ports, ct); }   // CR-135
        catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogWarning(ex, "The stale outputs of the stations could not be cleared. {EventCode}", "PLC_SWEEP_FAILED"); }
        try { await AutoRecreateAsync(ports, ct); }   // CR-135
        catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogWarning(ex, "The failed requests could not be taken again. {EventCode}", "REQUEST_AUTO_RECREATE_FAILED"); }
        try { await AssignAsync(ports, ct); }
        catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogWarning(ex, "The AMR of a task could not be asked from the RCS. {EventCode}", "PLC_AMR_QUERY_FAILED"); }
        try { await handshake.ExitByStatusAsync(dispatcher.QueryAsync, ct); }
        catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogWarning(ex, "The RCS task status could not be checked. {EventCode}", "RCS_PLAN_EXIT_QUERY_FAILED"); }
        try { await handshake.ProbeWaitingAsync(dispatcher.QueryAsync, ct); }   // CR-163: log only
        catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogWarning(ex, "The RCS task status probe failed. {EventCode}", "RCS_TASK_STATUS_PROBE_FAILED"); }
        try { await handshake.WarnOverdueAsync(ct); }
        catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogWarning(ex, "The waiting steps could not be checked. {EventCode}", "WAIT_CHECK_FAILED"); }
        try { await FeedbackAsync(ports, ct); }
        catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogError(ex, "Mission_Feedback could not be prepared. {EventCode}", "PLC_FEEDBACK_FAILED"); }
        await WriteAsync(ct);
    }

    /// <summary>CR-135: a station that still holds its request after the order failed for a system cause gets the order again, a few times and after a wait.</summary>
    private async Task AutoRecreateAsync(IReadOnlyList<Port> ports, CancellationToken ct)
    {
        var live = ports.Where(p => !p.Shadow).ToDictionary(p => p.Station, StringComparer.OrdinalIgnoreCase);
        if (live.Count == 0) return;
        var o = options.Value;
        foreach (var (station, key) in await plans.AutoRecreateAsync(activations, live.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase), o.AutoRecreateMax, TimeSpan.FromSeconds(Math.Max(0, o.AutoRecreateDelaySeconds)), ct))
        {
            events.Log(PlcLogLevel.Warning, live[station].PlcId, station, "PLAN_REQUEST_AUTO_RECREATED", $"{key}: the station still holds its request; WCS creates the order again", WCS.Application.Logging.LogArgs.Of(("key", key)));
            logger.LogWarning("The order {Key} of {Station} failed and the station still asks: WCS takes the request again. {EventCode}", key, station, "REQUEST_AUTO_RECREATED");
        }
    }

    private static readonly string[] Outputs = [PlcSignalNames.RequestTransfer, PlcSignalNames.Feedback];

    /// <summary>
    /// CR-135 (project owner, proposal 3): after WCS started, or after the link of a station came back, a CLEAN station whose AGV_ / Mission_Feedback register holds an old value gets 0 written
    /// (through the same guarded write queue). A station that is in the middle of something - an open step, an open order, a write waiting - is never touched: a person looks at it.
    /// </summary>
    private async Task SweepAsync(IReadOnlyList<Port> ports, CancellationToken ct)
    {
        if (!options.Value.ClearStaleOutputs) return;
        foreach (var port in ports.Where(p => !p.Shadow))
        {
            var handler = runtime.Handler(port.Station);
            if (handler is null) continue;
            if (handler.Read(PlcSignalNames.MissionRequest) is not { Quality: PointQuality.Good or PointQuality.Simulated }) { activations.Lost(port.Station); continue; }
            if (!activations.NeedsSweep(port.Station)) continue;
            activations.Swept(port.Station);   // looked at once; a failed read is not tried again every cycle
            var clean = await uow.ExecuteAsync(async t =>
            {
                if ((await repo.OpenStatesAsync(t)).Count > 0) return false;
                if ((await repo.OpenWritesAsync(t)).Any(w => string.Equals(w.Station, port.Station, StringComparison.OrdinalIgnoreCase))) return false;
                foreach (var r in await repo.ListSignalsAsync(t))
                    if (string.Equals(r.Station, port.Station, StringComparison.OrdinalIgnoreCase) && r.OrderId is { } id && await routing.GetOrderAsync(id, t) is { IsTerminal: false }) return false;
                return true;
            }, ct);
            if (!clean) { events.Log(PlcLogLevel.Info, port.PlcId, port.Station, "PLAN_SWEEP_SKIPPED", "The station is in the middle of a step or an order: its outputs are left to a person", WCS.Application.Logging.LogArgs.Of()); continue; }
            foreach (var signal in Outputs)
            {
                var read = await runtime.ReadNowAsync(port.PlcId, port.Station, signal, ct);
                if (read is not { Success: true, Value: { } v } || !TryInt(v, out var now) || now == 0) continue;
                await uow.ExecuteAsync(async t => { repo.Add(new PlcWriteRecord(port.Station, signal, 0, Guid.Empty, false, clock.UtcNow)); return 0; }, ct);
                events.Log(PlcLogLevel.Warning, port.PlcId, port.Station, "PLAN_OUTPUT_CLEARED", $"{signal} held {now} with nothing running: WCS writes 0", WCS.Application.Logging.LogArgs.Of(("signal", signal), ("value", now)));
                logger.LogWarning("{Signal} of {Station} held {Value} with nothing running: WCS clears it. {EventCode}", signal, port.Station, now, "PLC_OUTPUT_CLEARED");
            }
        }
    }

    private async Task ReadAsync(Port port, CancellationToken ct)
    {
        var handler = runtime.Handler(port.Station);
        if (handler is null) return;
        foreach (var signal in Inputs)
        {
            // only a value that is really read now: a lost link or a stale value never moves anything
            if (handler.Read(signal) is not { Quality: PointQuality.Good or PointQuality.Simulated, Value: { } point } || !TryInt(point, out var value)) continue;
            var memory = await uow.ExecuteAsync(async t =>
            {
                var row = await repo.GetSignalAsync(port.Station, signal, t);
                var raised = false; var changed = false;
                if (row is null)
                {   // the first value ever seen is only remembered: what stood there before WCS looked is not a new signal
                    row = new PlcSignalMemory(port.Station, signal, value, clock.UtcNow);
                    row.Take(null);
                    repo.Add(row);
                }
                else if (row.Change(value, clock.UtcNow))
                {
                    events.Log(PlcLogLevel.Info, port.PlcId, port.Station, "PLAN_SIGNAL_CHANGED", $"{signal} = {value}", WCS.Application.Logging.LogArgs.Of(("signal", signal), ("value", value)));
                    raised = value != 0; changed = true;
                }
                // CR-107: manual trigger mode - a new request waits for an operator to create the task (an operator offer goes through)
                if (raised && signal == PlcSignalNames.MissionRequest && value is 1 or 2 && row.Note is null && await plans.ManualTriggerAsync(t))
                {
                    row.Ignore($"{PlcSignalMemory.ManualCreateNote}: waits for an operator to create the task");
                    events.Log(PlcLogLevel.Info, port.PlcId, port.Station, "PLAN_REQUEST_MANUAL", $"{signal} = {value}: manual trigger mode, waits for an operator", WCS.Application.Logging.LogArgs.Of(("signal", signal), ("value", value)));
                }
                return (row.Value, row.ChangedAt, row.Handled, row.Note, Raised: raised, Changed: changed);
            }, ct);
            // CR-107: a step that has not let the AMR in yet is paused when its station drops the request
            if (memory.Changed && signal == PlcSignalNames.MissionRequest) await handshake.RequestChangedAsync(port.Location, memory.Value, ct);
            // CR-101: a request raised again right after the last counted one is a bouncing signal
            if (memory.Raised && memory.Value != 10 && signal == PlcSignalNames.MissionRequest && !activations.Count(port.Station, memory.ChangedAt, TimeSpan.FromSeconds(options.Value.RequestRepeatSeconds)))
            {
                await uow.ExecuteAsync(async t =>
                {
                    if (await repo.GetSignalAsync(port.Station, signal, t) is { } row && row.ChangedAt == memory.ChangedAt)
                    {   // CR-135: not dropped: the request waits for the bounce time and is then taken (or cleared if the signal returns to 0)
                        row.Refuse($"{PlcSignalMemory.BounceDeferredNote}: raised again within {options.Value.RequestRepeatSeconds} s; waits");
                        events.Log(PlcLogLevel.Warning, port.PlcId, port.Station, "PLAN_REQUEST_REFUSED", $"{signal} = {row.Value}: raised again too soon, waits", WCS.Application.Logging.LogArgs.Of(("signal", signal), ("value", row.Value), ("code", "REQUEST_BOUNCE")));
                    }
                    return 0;
                }, ct);
                continue;
            }
            if (memory.Handled || memory.Value == 0) continue;
            // CR-135: a request that waits for the bounce time is taken once the time has passed
            if (signal == PlcSignalNames.MissionRequest && memory.Note is { } waiting && waiting.StartsWith(PlcSignalMemory.BounceDeferredNote, StringComparison.Ordinal)
                && !activations.Count(port.Station, clock.UtcNow, TimeSpan.FromSeconds(options.Value.RequestRepeatSeconds))) continue;

            if (signal == PlcSignalNames.MissionRequest && memory.Value == 10)
            {   // CR-107: error 10 of the station latches its active step; it never creates an order
                if (await handshake.TryRealSignalAsync(port.Station, port.Location, signal, memory.Value, memory.ChangedAt, ct))
                    await uow.ExecuteAsync(async t =>
                    {
                        if (await repo.GetSignalAsync(port.Station, signal, t) is { } row && row.ChangedAt == memory.ChangedAt) row.Ignore("PLC_ERROR: the active step is latched");
                        return 0;
                    }, ct);
            }
            else if (signal == PlcSignalNames.MissionRequest)
            {
                var entry = await requests.RealRequestAsync(port.Station, port.PlcId, port.Location, memory.Value, memory.ChangedAt, ct);
                await uow.ExecuteAsync(async t =>
                {
                    if (await repo.GetSignalAsync(port.Station, signal, t) is not { } row || row.ChangedAt != memory.ChangedAt) return 0;
                    if (entry.Result == "Accepted") row.Take(entry.OrderId);
                    else if (entry.Code == PlcSignalHandshake.StationRequestOpen)
                    {   // CR-101: dropped for good. The order id stays: Mission_Feedback keeps following the running order
                        row.Ignore($"{entry.Code}: {entry.Detail}");
                        events.Log(PlcLogLevel.Warning, port.PlcId, port.Station, "PLAN_REQUEST_REFUSED", $"{signal} = {row.Value}: {entry.Code} - {entry.Detail}", WCS.Application.Logging.LogArgs.Of(("signal", signal), ("value", row.Value), ("code", entry.Code)));
                    }
                    else if (row.Refuse($"{entry.Code}: {entry.Detail}"))
                    {
                        events.Log(PlcLogLevel.Warning, port.PlcId, port.Station, "PLAN_REQUEST_REFUSED", $"{signal} = {row.Value}: {entry.Code} - {entry.Detail}", WCS.Application.Logging.LogArgs.Of(("signal", signal), ("value", row.Value), ("code", entry.Code)));
                        logger.LogWarning("PLC request {Value} of {Station} is not taken yet: {Code} {Detail}. {EventCode}", row.Value, port.Station, entry.Code, entry.Detail, "PLC_REQUEST_WAITING");
                    }
                    return 0;
                }, ct);
            }
            else if (await handshake.TryRealSignalAsync(port.Station, port.Location, signal, memory.Value, memory.ChangedAt, ct))
                await uow.ExecuteAsync(async t =>
                {
                    if (await repo.GetSignalAsync(port.Station, signal, t) is { } row && row.ChangedAt == memory.ChangedAt) row.Take(null);
                    return 0;
                }, ct);
        }
    }

    /// <summary>
    /// CR-108 (project owner, as the test app): a station that no longer asks for at least the bounce time (RouteEngine:RequestRepeatSeconds). Its waiting order (value not 1) is cancelled while nothing was sent to the RCS; its open request to receive a rack
    /// (value not 2) is closed, so no task brings it one. Nothing is written to the PLC.
    /// </summary>
    private async Task WithdrawnAsync(IReadOnlyList<Port> ports, CancellationToken ct)
    {
        if (!options.Value.CancelWaitingOnWithdraw) return;
        var hold = TimeSpan.FromSeconds(Math.Max(0, options.Value.RequestRepeatSeconds));   // a signal back to 0 for a moment is a bounce (CR-101), not a withdrawal
        foreach (var port in ports)
        {
            var row = await uow.ExecuteAsync(async t => await repo.GetSignalAsync(port.Station, PlcSignalNames.MissionRequest, t) is { } r ? (r.Value, r.ChangedAt, r.OrderId) : ((int, DateTimeOffset, Guid?)?)null, ct);
            if (row is not { } x || clock.UtcNow - x.Item2 < hold) continue;
            var (value, _, orderId) = x;
            if (value != 1 && orderId is { } id && await engine.WithdrawRequestAsync(id, port.Location, value, ct))
                events.Log(PlcLogLevel.Warning, port.PlcId, port.Station, "PLAN_REQUEST_WITHDRAWN", $"PLC_MissionRequest = {value}: the waiting order is cancelled", WCS.Application.Logging.LogArgs.Of(("value", value)));
            if (value == 2) continue;
            await uow.ExecuteAsync(async t =>
            {
                if (await routing.FindOpenReceiveRequestAsync(port.Location, t) is { Source: PlcSignalNames.Actor } open)
                {
                    open.Withdraw(clock.UtcNow);
                    events.Log(PlcLogLevel.Warning, port.PlcId, port.Station, "PLAN_RECEIVE_WITHDRAWN", $"PLC_MissionRequest = {value}: the request to receive a rack is closed", WCS.Application.Logging.LogArgs.Of(("value", value)));
                }
                return 0;
            }, ct);
        }
    }

    /// <summary>
    /// CR-098 (project owner): Mission_Feedback is wanted as soon as the RCS has given the task to an AMR, not only when the AMR reaches the station. While the leg of a watched request has no AMR, the RCS is
    /// asked (queryTaskStatus); the AMR is taken only from a task that is EXECUTING (or already completed): a task that is still queued is not an AMR at work. It sends nothing.
    /// </summary>
    private async Task AssignAsync(IReadOnlyList<Port> ports, CancellationToken ct)
    {
        if (ports.Count == 0) return;
        var waiting = await uow.ExecuteAsync(async t =>
        {
            var list = new List<(Guid LegId, string RequestCode)>();
            foreach (var port in ports)
            {
                if (await repo.GetSignalAsync(port.Station, PlcSignalNames.MissionRequest, t) is not { OrderId: { } orderId }) continue;
                if (await routing.GetOrderAsync(orderId, t) is not { IsTerminal: false } order) continue;
                if (order.Legs.OrderByDescending(l => l.Sequence).FirstOrDefault() is { IsTerminal: false, AgvTaskCode: not null, RobotCode: null } leg) list.Add((leg.Id, leg.AgvRequestCode));
            }
            return list;
        }, ct);
        foreach (var (legId, requestCode) in waiting)
        {
            if (!throttle.IsDue(legId, clock.UtcNow, AskForAmr)) continue;
            throttle.Checked(legId, clock.UtcNow, false);
            var info = await dispatcher.QueryAsync(requestCode, ct);
            if (info.Status is not (RcsTaskStatus.Executing or RcsTaskStatus.Completed) || string.IsNullOrWhiteSpace(info.AgvCode)) continue;
            await uow.ExecuteAsync(async t =>
            {
                if (await routing.GetLegAsync(legId, t) is not { IsTerminal: false, RobotCode: null } leg) return 0;
                leg.RecordRobot(info.AgvCode, clock.UtcNow);
                routing.Add(new RoutingEvent(leg.OrderId, leg.Id, null, "LEG_ROBOT_ASSIGNED", leg.RobotCode, "RCS", clock.UtcNow));
                return 0;
            }, ct);
        }
    }

    /// <summary>The register of the station that sent the last request follows that order.</summary>
    private Task FeedbackAsync(IReadOnlyList<Port> ports, CancellationToken ct) => uow.ExecuteAsync(async t =>
    {
        var drops = await IncomingDropsAsync(t);
        foreach (var port in ports)
        {
            if (await repo.GetSignalAsync(port.Station, PlcSignalNames.MissionRequest, t) is not { OrderId: { } orderId }) continue;
            if (await routing.GetOrderAsync(orderId, t) is not { } order) continue;
            var last = await repo.LastWriteAsync(port.Station, PlcSignalNames.Feedback, orderId, t);
            // CR-107: the step of this station decides first: its cycle ended (0), a latched error (10), a failed PLC evaluation or a cancelled step (0)
            var step = order.Legs.OrderByDescending(l => l.Sequence).FirstOrDefault() is { } leg0 ? (await repo.ListStatesAsync(leg0.Id, t))
                .Where(s => string.Equals(s.Phase == LegPhase.Pick ? leg0.SourceLocationCode : leg0.DestinationLocationCode, port.Location, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(s => s.Phase).FirstOrDefault() : null;
            // CR-164: the own order has ended and another order is bringing a rack here: that order tells the station its AMR (CR-154). Both writing made the register flip. A latched PLC error stays.
            var faulted = step is { Stage: LegTriggerStage.Failed } && step.Note?.StartsWith(RcsPlanHandshake.FaultNote, StringComparison.Ordinal) == true;
            if (order.IsTerminal && !faulted && drops.ContainsKey(port.Location)) continue;
            int value;
            if (step is { Stage: LegTriggerStage.Completed }) value = 0;
            else if (step is { Stage: LegTriggerStage.Failed }) value = step.Note?.StartsWith(RcsPlanHandshake.FaultNote, StringComparison.Ordinal) == true ? 10 : 0;
            else if (order.State is OrderState.Cancelled or OrderState.Completed or OrderState.Redirected) value = 0;
            else if (order.State is OrderState.Failed or OrderState.ReconciliationRequired) value = 10;
            else if (order.Legs.OrderByDescending(l => l.Sequence).FirstOrDefault(l => l.RobotCode is not null)?.RobotCode is { } robot)
                value = await plans.AmrNumberAsync(order.ProcessCode, robot, t);
            else value = 0;
            if (last?.Value != value) repo.Add(new PlcWriteRecord(port.Station, PlcSignalNames.Feedback, value, orderId, port.Shadow, clock.UtcNow));
        }
        await DropFeedbackAsync(ports, drops, t);
        return 0;
    }, ct);

    /// <summary>
    /// CR-154 (project owner 2026-12-13, changes CR-122): the station that only RECEIVES the rack (the drop of a leg; it did not make the request of the order) is told the AMR as soon as WCS has created the
    /// order and the RCS has answered which AMR carries the task - Mission_Feedback = the AMR number (the CR-098 numbering), the same value the requesting station gets - not only when the AMR reaches the
    /// door. AGV_RequestTranfer of that station is still written when the AMR reaches the door (unchanged). A station that has an order of its own open (it made a request) keeps the value of its own order
    /// (the CR-107 / CR-098 rule above); the arrival at its door still writes as in CR-122. A drop station is cleared (0) when the order ended before the AMR came (cancelled, failed). No new switch.
    /// </summary>
    private async Task<Dictionary<string, (TransportOrder Order, string Robot)>> IncomingDropsAsync(CancellationToken t)
    {
        var drops = new Dictionary<string, (TransportOrder Order, string Robot)>(StringComparer.OrdinalIgnoreCase);
        foreach (var id in await routing.ListOpenOrderIdsAsync(200, t))   // the states of a leg are created only when the AMR gets to a door: the order and its leg are the source
        {
            if (await routing.GetOrderAsync(id, t) is not { IsTerminal: false, ExecutionMode: ExecutionMode.Real } order) continue;
            if (order.Legs.OrderByDescending(l => l.Sequence).FirstOrDefault() is not { IsTerminal: false, RobotCode: { Length: > 0 } robot, DestinationLocationCode: { Length: > 0 } station } leg) continue;
            if (await repo.GetStateAsync(leg.Id, LegPhase.Drop, t) is { Stage: LegTriggerStage.Completed or LegTriggerStage.Failed }) continue;   // the drop is over: the cycle cleared the station
            if (await plans.EnabledAsync(order.ProcessCode, t) is null) continue;
            drops.TryAdd(station, (order, robot));
        }
        return drops;
    }

    private async Task DropFeedbackAsync(IReadOnlyList<Port> ports, Dictionary<string, (TransportOrder Order, string Robot)> drops, CancellationToken t)
    {
        if (ports.Count == 0) return;
        var recent = (await repo.RecentWritesAsync(300, t)).Where(w => w.Signal == PlcSignalNames.Feedback).OrderByDescending(w => w.CreatedAt).ToList();
        foreach (var port in ports)
        {
            var own = (await repo.GetSignalAsync(port.Station, PlcSignalNames.MissionRequest, t))?.OrderId;
            var owner = own is { } mine && await routing.GetOrderAsync(mine, t) is { IsTerminal: false };
            if (owner) continue;   // the requesting station of an open order: its own order decides (above)
            if (drops.TryGetValue(port.Location, out var drop))
            {
                var value = await plans.AmrNumberAsync(drop.Order.ProcessCode, drop.Robot, t);
                var last = await repo.LastWriteAsync(port.Station, PlcSignalNames.Feedback, drop.Order.Id, t);
                if (last?.Value != value)
                {
                    repo.Add(new PlcWriteRecord(port.Station, PlcSignalNames.Feedback, value, drop.Order.Id, port.Shadow, clock.UtcNow));
                }
            }
            else if (recent.FirstOrDefault(w => w.Value != 0 && string.Equals(w.Station, port.Station, StringComparison.OrdinalIgnoreCase)) is { } held
                && held.OrderId != Guid.Empty
                && held.OrderId != own   // CR-164: the value of the station's OWN order is decided above (10 of a failed order stays); clearing it here made the register flip 10 / 0 every cycle
                && !recent.Any(w => w.Value == 0 && w.OrderId == held.OrderId && w.CreatedAt >= held.CreatedAt && string.Equals(w.Station, port.Station, StringComparison.OrdinalIgnoreCase))   // not cleared yet
                && await routing.GetOrderAsync(held.OrderId, t) is { IsTerminal: true })
                repo.Add(new PlcWriteRecord(port.Station, PlcSignalNames.Feedback, 0, held.OrderId, port.Shadow, clock.UtcNow));   // the order ended before the AMR came: the station is cleared
        }
    }

    private async Task WriteAsync(CancellationToken ct)
    {
        var due = await uow.ExecuteAsync(async t =>
        {
            var now = clock.UtcNow;
            return (await repo.OpenWritesAsync(t)).Select(w => (w.Id, w.Station, w.Signal, w.Value, w.OrderId, w.Shadow, w.CreatedAt, Wait: w.State == PlcWriteState.Failed && now - w.UpdatedAt < RetryFailedWrite)).ToList();
        }, ct);
        // CR-100: only the newest value of a register is written. The two AGV_ signals of a station share one register, so they count as one
        static string Register(string station, string signal) => station.ToUpperInvariant() + ":" + (signal is PlcSignalNames.RequestTransfer or PlcSignalNames.TransferCompleted ? "AGV" : signal);
        var newest = due.GroupBy(w => Register(w.Station, w.Signal)).ToDictionary(g => g.Key, g => g.Last().Id);
        var blocked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var w in due)   // oldest first: a station's values keep their order
        {
            if (!blocked.Add(w.Station)) continue;
            var superseded = newest[Register(w.Station, w.Signal)] != w.Id;
            if (w.Wait && !superseded) continue;
            PlcWriteState state; string? detail = null;
            var over = await uow.ExecuteAsync(async t => await routing.GetOrderAsync(w.OrderId, t) is { IsTerminal: true }, ct);
            if (superseded) { state = PlcWriteState.Cancelled; detail = "A newer value waits for the same register"; }
            else if (over && w.Signal != PlcSignalNames.Feedback && w.Value != 0) state = PlcWriteState.Cancelled;   // CR-107: the clearing 0 is still written
            else if (over && clock.UtcNow - w.CreatedAt > TimeSpan.FromSeconds(options.Value.StaleWriteSeconds)) { state = PlcWriteState.Cancelled; detail = $"The order ended and the value waited longer than {options.Value.StaleWriteSeconds} s"; }
            else if (w.Shadow) { state = PlcWriteState.Shadow; detail = "Shadow run: not sent"; }
            else
            {
                var plc = runtime.Handler(w.Station)?.PlcId;
                if (plc is null) { state = PlcWriteState.Failed; detail = "The station has no running PLC connection"; }
                else
                {
                    var result = await runtime.WriteAsync(plc, w.Station, w.Signal, PointValue.OfInt(w.Value), "plc-cycle", ct, handshake: true);
                    if (result.Success) state = PlcWriteState.Sent;
                    else if (result.IsAmbiguous)
                    {   // never sent again by itself: read it back once
                        var read = await runtime.ReadNowAsync(plc, w.Station, w.Signal, ct);
                        var proven = read is { Success: true, Value: { } v } && TryInt(v, out var got) && got == w.Value;
                        state = proven ? PlcWriteState.Sent : PlcWriteState.Unknown; detail = proven ? "Confirmed by reading back" : result.Message ?? result.Code;
                    }
                    else { state = PlcWriteState.Failed; detail = $"{result.Code}: {result.Message}"; }
                }
            }
            await uow.ExecuteAsync(async t =>
            {
                if (await repo.GetWriteAsync(w.Id, t) is not { IsOpen: true } row) return 0;
                var changed = row.State != state || row.Detail != detail;
                row.Result(state, detail, clock.UtcNow);
                if (changed && state is PlcWriteState.Failed or PlcWriteState.Unknown)
                    logger.LogError("PLC write {Signal} = {Value} at {Station} is {State}: {Detail}. {EventCode}", w.Signal, w.Value, w.Station, state, detail, "PLC_PLAN_WRITE_FAILED");
                return 0;
            }, ct);
            if (state is PlcWriteState.Sent or PlcWriteState.Shadow or PlcWriteState.Cancelled) blocked.Remove(w.Station);
        }
    }

    private static bool TryInt(PointValue value, out int result)
    {
        try { result = Convert.ToInt32(value.Value); return true; }
        catch (Exception ex) when (ex is FormatException or InvalidCastException or OverflowException) { result = 0; return false; }
    }
}
