using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using WCS.Application.Abstractions;
using WCS.Application.Auth;
using WCS.Application.Common;
using WCS.Application.Plc;
using WCS.Domain.Common;
using WCS.Application.RcsIntegration;
using WCS.Domain.Rcs;
using WCS.Domain.Routing;
using WCS.Domain.Users;

namespace WCS.Application.Routing;

/// <summary>What a callback did on a planned leg. Defer = it belongs to a step that has not been reached: it stays in the inbox and is looked at again (CR-086).</summary>
public sealed record PlanCallbackResult(bool Applied, string Message, bool Defer = false);

/// <summary>
/// CR-083 / CR-086: the running of a plan in Real mode. At a PLC station, in the order the project owner confirmed: arrival callback → WCS asks the PLC (AGV_RequestTranfer 1 / 4) → PLC ready (1 / 2) →
/// continueTask → "left" callback → WCS reports it (AGV_TranferCompleted 3 / 6) → PLC mission completed = 2 → the pick / drop is recorded. At a location WITHOUT a PLC (buffer, manual QC) the destination was
/// reserved from the WCS inventory when the order was created: the arrival releases the continueTask and the "left" callback records the pick / drop. Nothing times out into success; a value that does not fit
/// the step changes nothing. The PLC values come from the PLC simulation while it is switched on, otherwise from the physical PLC (plan mode Shadow or Live) - never from both.
/// </summary>
public sealed class RcsPlanHandshake(IUnitOfWork uow, IRcsPlanRepository repo, RcsPlanService plans, IRoutingRepository routing, ILocationRepository locations, IRouteEngine engine, StationTransactionService stations,
    IRcsSequenceContinue continues, RcsIntegrationService integration, IRcsIntegrationRepository integrationRepo, PlcSimulationState simulation, PlcHandshakeState registers, IPlcEvents plcEvents, IClock clock,
    IRcsDispatchGuard guard, IRcsClient rcsClient, WCS.Application.Fleet.IRcsFleetRepository fleet, WCS.Application.Fleet.IRcsFleetQuery fleetQuery, PlanRuntimeMemory memory, IOptions<RouteEngineOptions> routeOptions, ILogger<RcsPlanHandshake> logger)
{
    public const string TriggerPrefix = "seq:";
    /// <summary>CR-107: a step ended by a PLC error 10 or a PLC failure while the AMR is in the station: AGV_ 0, Mission_Feedback 10 until an Admin resets. A failed PLC evaluation: 0 / 0.</summary>
    public const string FaultNote = "FAULT", TypeANote = "PLC_FAILED";
    private const string InStation = "while the AMR is in the station";

    private static string Station(TransportLeg leg, LegPhase phase) => phase == LegPhase.Pick ? leg.SourceLocationCode! : leg.DestinationLocationCode!;
    private static RcsPlanPhase Part(Running r, LegPhase phase) => r.Plan.At(phase, Station(r.Leg, phase));
    private static int RequestValue(LegPhase p) => p == LegPhase.Pick ? PlcSignalNames.RequestPick : PlcSignalNames.RequestDrop;
    private static int DoneValue(LegPhase p) => p == LegPhase.Pick ? PlcSignalNames.PickDone : PlcSignalNames.DropDone;
    private static int ReadyValue(LegPhase p) => p == LegPhase.Pick ? 1 : 2;

    private sealed record Running(TransportOrder Order, TransportLeg Leg, RcsPlanDefinition Plan);

    /// <summary>Shadow: the physical PLC is read, nothing is written and no continueTask is sent. The simulation is never a shadow.</summary>
    private bool Shadow(RcsPlanDefinition plan) => !simulation.Active && plan.RealPlc == RealPlcModes.Shadow;

    private async Task<Running?> RunningAsync(Guid legId, CancellationToken t)
    {
        if (await routing.GetLegAsync(legId, t) is not { } leg || leg.IsTerminal || leg.DestinationLocationCode is null) return null;
        var order = await routing.GetOrderAsync(leg.OrderId, t);
        if (order is null || order.IsTerminal || order.ExecutionMode != ExecutionMode.Real) return null;
        return await plans.EnabledAsync(order.ProcessCode, t) is { } plan ? new Running(order, leg, plan) : null;
    }

    private async Task<bool> HasPlcAsync(string code, CancellationToken t) => await locations.GetByCodeAsync(code, t) is { RequiresPlcPermission: true };

    private async Task<LegTriggerState> StateAsync(Running r, LegPhase phase, CancellationToken t)
    {
        if (await repo.GetStateAsync(r.Leg.Id, phase, t) is { } known) return known;
        var state = new LegTriggerState(r.Leg.Id, r.Order.Id, phase, clock.UtcNow);
        repo.Add(state);
        return state;
    }

    private void Event(Running r, string kind, string detail, string source) =>
        routing.Add(new RoutingEvent(r.Order.Id, r.Leg.Id, null, kind, detail.Length > 1000 ? detail[..1000] : detail, source, clock.UtcNow));

    /// <summary>One WCS → PLC value: to the simulated register, or saved for the physical PLC (sent by the real PLC cycle). Staged inside the caller's unit of work.</summary>
    private void Output(Running r, string station, int value, LegPhase phase, string signal)
    {
        if (simulation.Active && signal == PlcSignalNames.Feedback) return;   // the PLC simulation has no Mission_Feedback register
        if (!simulation.Active)
        {
            repo.Add(new PlcWriteRecord(station, signal, value, r.Order.Id, Shadow(r.Plan), clock.UtcNow));
            return;
        }
        registers.SetRegister(station, value);
        plcEvents.Log(WCS.Domain.Plc.PlcLogLevel.Info, null, station, "SIM_SIGNAL", $"WCS -> PLC {signal} = {value} [simulated, process plan]",
            WCS.Application.Logging.LogArgs.Of(("signal", signal), ("value", value), ("direction", "WcsToPlc"), ("orderId", r.Order.Id.ToString()), ("step", phase.ToString()), ("simulated", true)));
        registers.Add(new SignalEntry(0, clock.UtcNow, station, signal, value.ToString(), "WcsToPlc", "Written", signal == PlcSignalNames.RequestTransfer ? "REQUEST_TRANSFER" : "TRANSFER_COMPLETED",
            $"{phase}: process plan", null, r.Order.Id, null, $"{phase} {(signal == PlcSignalNames.RequestTransfer ? "3-4" : "5-6")}"));
    }

    /// <summary>The decision to let the AMR go on, saved with its continueTask request. In shadow no request is made.</summary>
    private async Task ReleaseAsync(Running r, LegTriggerState state, string location, string by, string why, CancellationToken t)
    {
        var seq = Part(r, state.Phase).TaskSeq;
        state.Permitted(by, clock.UtcNow);
        if (Shadow(r.Plan)) { Event(r, "RCS_PLAN_SHADOW", $"{location} {state.Phase}: {why}; SHADOW - continueTask taskSeq {seq} is NOT sent", by); return; }
        await integration.EnqueueSequenceAsync(r.Leg.AgvRequestCode, TriggerPrefix + seq, location, t);
        Event(r, "RCS_PLAN_PERMITTED", $"{location} {state.Phase}: {why}; continueTask taskSeq {seq}", by);
    }

    private async Task<RcsCallResult?> SendContinueAsync(Running r, LegPhase phase, CancellationToken ct)
    {
        if (Shadow(r.Plan)) return null;
        // while dispatch is not allowed (recovery) the request stays Pending and the integration pass sends it later
        return guard.Check().Allowed ? await continues.ContinueSequenceAsync(r.Leg.AgvRequestCode, Part(r, phase).TaskSeq, Station(r.Leg, phase), ct) : new RcsCallResult(RcsCallOutcome.Unknown, null, guard.Check().Code);
    }

    // ================================================================================ callbacks
    /// <summary>A stored callback of a leg. NULL = the leg has no running plan (the callback is handled as before).</summary>
    public async Task<PlanCallbackResult?> OnCallbackAsync(Guid legId, string method, string? position, string? robotCode = null, CancellationToken ct = default)
    {
        Running? running = null; LegPhase moved = LegPhase.Pick; var send = false; var hand = false;
        var result = await uow.ExecuteAsync<PlanCallbackResult?>(async t =>
        {
            send = hand = false;
            if (await RunningAsync(legId, t) is not { } r) return null;
            running = r;
            // CR-086: the first AMR a callback names is the AMR of the leg (Mission_Feedback follows it); a later change is left to the status query rules (CR-028)
            if (r.Leg.RobotCode is null && !string.IsNullOrWhiteSpace(robotCode)) r.Leg.RecordRobot(robotCode.Trim(), clock.UtcNow);
            if (await StepOfAsync(r, method, position, t) is not { } step)
            {
                Event(r, "LEG_RCS_CALLBACK", $"{method} at {position ?? "-"} (not a step of the plan)", "RCS");
                return new(false, "Not a step of the process plan; recorded only");
            }
            var (phase, arrive, byMethod) = step;
            var state = await StateAsync(r, phase, t);
            moved = phase;
            if (byMethod) Event(r, "LEG_RCS_CALLBACK", $"{method} at {position ?? "-"}: taken as the {(arrive ? "arrival" : "departure")} of the {phase} by its method (expected position {(arrive ? Part(r, phase).ArrivePosition : Part(r, phase).LeftPosition)})", "RCS");
            var plc = await HasPlcAsync(Station(r.Leg, phase), t);
            var done = arrive ? await ArriveCoreAsync(r, state, "RCS", plc, t) : await LeftCoreAsync(r, state, "RCS", plc, t);
            if (done.Applied && !plc) { send = arrive; hand = !arrive; }
            return done;
        }, ct);
        if (result is not { } outcome) return null;
        if (send) await SendContinueAsync(running!, moved, ct);
        if (hand) await HandOverAsync(legId, moved, ConfirmationSource.Rcs, "RCS", ct);
        logger.LogInformation("RCS plan callback {Method} at {Position} for leg {LegId}: {Message}. {EventCode}", method, position, legId, outcome.Message, "RCS_PLAN_CALLBACK");
        return outcome;
    }

    /// <summary>
    /// Which step of the leg a callback reports. First: method AND position of the pick or drop. CR-094 (project owner, option A): otherwise the METHOD decides - for the part that waits for exactly that
    /// callback now (an arrival while the step waits for the AMR, "AMR left" while the AMR was released into the station) - unless the position clearly belongs to the OTHER stop of the leg.
    /// </summary>
    private async Task<(LegPhase Phase, bool Arrive, bool ByMethod)?> StepOfAsync(Running r, string method, string? position, CancellationToken t)
    {
        static bool Same(string? a, string? b) => a is not null && string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        LegPhase[] phases = [LegPhase.Pick, LegPhase.Drop];
        foreach (var phase in phases)
        {
            var part = Part(r, phase);
            var arrive = Same(method, part.ArriveMethod) && Same(position, part.ArrivePosition);
            if (arrive || Same(method, part.LeftMethod) && Same(position, part.LeftPosition)) return (phase, arrive, false);
        }
        foreach (var phase in phases)
        {
            var part = Part(r, phase);
            var arrive = Same(method, part.ArriveMethod);
            if (!arrive && !Same(method, part.LeftMethod)) continue;
            var otherPhase = phase == LegPhase.Pick ? LegPhase.Drop : LegPhase.Pick; var other = Part(r, otherPhase);
            if (Same(position, other.ArrivePosition) || Same(position, other.LeftPosition) || Same(position, Station(r.Leg, otherPhase))) continue;
            var stage = (await repo.GetStateAsync(r.Leg.Id, phase, t))?.Stage ?? LegTriggerStage.AwaitArrival;
            if (stage == (arrive ? LegTriggerStage.AwaitArrival : LegTriggerStage.Continuing)) return (phase, arrive, true);
        }
        return null;
    }

    private async Task<PlanCallbackResult> ArriveCoreAsync(Running r, LegTriggerState state, string by, bool plc, CancellationToken t)
    {
        if (state.Stage == LegTriggerStage.Paused && state.ArrivedAt is null)
        {   // CR-107: the AMR reached the door of a paused step: the PLC is asked as usual, the AMR is let in only after the operator lets the step go on
            state.ArrivedWhilePaused(by, clock.UtcNow);
            var at = Station(r.Leg, state.Phase);
            if (plc) { Output(r, at, RequestValue(state.Phase), state.Phase, PlcSignalNames.RequestTransfer); await ArrivalFeedbackAsync(r, at, state.Phase, by, t); }
            Event(r, "RCS_PLAN_ARRIVED", $"{at} {state.Phase}: AMR arrived while the step is paused (the station dropped its request)", by);
            return new(true, $"{state.Phase}: arrived; the step is paused");
        }
        if (state.Stage != LegTriggerStage.AwaitArrival) return new(false, $"{state.Phase}: the arrival is already recorded ({state.Stage})");
        if (state.Phase == LegPhase.Drop && (await repo.GetStateAsync(r.Leg.Id, LegPhase.Pick, t))?.Stage is not (LegTriggerStage.AwaitCompletion or LegTriggerStage.Completed or LegTriggerStage.Failed))
            return new(false, "The AMR has not left the pick station yet: the arrival at the drop waits", true);
        state.Arrived(by, clock.UtcNow);
        var station = Station(r.Leg, state.Phase);
        if (!plc)
        {
            await ReleaseAsync(r, state, station, by, "AMR arrived at a location without PLC (reserved from the WCS inventory)", t);
            return new(true, $"{state.Phase}: arrived, the AMR may go on");
        }
        Output(r, station, RequestValue(state.Phase), state.Phase, PlcSignalNames.RequestTransfer);
        await ArrivalFeedbackAsync(r, station, state.Phase, by, t);
        Event(r, "RCS_PLAN_ARRIVED", $"{station} {state.Phase}: AMR arrived; AGV_RequestTranfer = {RequestValue(state.Phase)}, waiting for PLC_ReaddyTranfer = {ReadyValue(state.Phase)}", by);
        return new(true, $"{state.Phase}: arrived, waiting for the PLC");
    }

    /// <summary>
    /// CR-122 (project owner, "as the sample code", WCS-Test HandshakeCoordinator: HandleAgvArrivingAtDoorAsync / ActivateDualPhaseDropAsync): when the AMR reaches the door of ANY PLC station - the
    /// station that made the request or not (a station that only asked to receive a rack, the other stop of a leg) - WCS writes Mission_Feedback = the number of the AMR together with AGV_RequestTranfer
    /// 1 / 4. Project owner 2026-12-03: the number sent to the PLC is 1, 2, 3 in the order WCS receives the AMRs from the RCS - the CR-098 numbering, the same as the requesting station gets - for
    /// the AMR the RCS reported. (The AGV code sent to the RCS when the task is created is a different matter: the plan's fixed AGV, or none so the RCS chooses - CR-092, unchanged.)
    /// No AMR reported yet: nothing is written (the sample writes only for a known AMR). Staged in the caller's unit of work.
    /// </summary>
    private async Task ArrivalFeedbackAsync(Running r, string station, LegPhase phase, string by, CancellationToken t)
    {
        var robot = r.Leg.RobotCode;
        if (string.IsNullOrWhiteSpace(robot)) return;
        var number = await plans.AmrNumberAsync(r.Order.ProcessCode, robot, t);
        // CR-154: a station that was told the AMR as soon as the RCS named it (the drop station) already holds this value of this order: it is not written a second time
        if (await repo.LastWriteAsync(station, PlcSignalNames.Feedback, r.Order.Id, t) is not { } before || before.Value != number) Output(r, station, number, phase, PlcSignalNames.Feedback);
        Event(r, "RCS_PLAN_FEEDBACK", $"{station} {phase}: Mission_Feedback = {number} (AMR {await plans.AmrLabelAsync(robot, t)}{(number == WCS.Domain.Rcs.RcsAgv.ErrorNumber ? ", not in the AGV table" : "")})", by);
    }

    private async Task<PlanCallbackResult> LeftCoreAsync(Running r, LegTriggerState state, string by, bool plc, CancellationToken t)
    {
        if (state.Stage is LegTriggerStage.AwaitArrival or LegTriggerStage.AwaitPermission) return new(false, $"{state.Phase}: the AMR has not been released yet: the departure waits", true);
        if (state.Stage != LegTriggerStage.Continuing) return new(false, $"{state.Phase}: a departure is not expected in step {state.Stage}");
        if (!Shadow(r.Plan))
        {
            var row = await integrationRepo.GetContinueAsync(r.Leg.AgvRequestCode, TriggerPrefix + Part(r, state.Phase).TaskSeq, t);
            if (row is null || row.State is RcsContinueState.Pending or RcsContinueState.Cancelled) return new(false, "The continueTask has not been sent yet: the departure waits", true);
        }
        state.Left(by, clock.UtcNow);
        var station = Station(r.Leg, state.Phase);
        if (!plc) { Event(r, "RCS_PLAN_LEFT", $"{station} {state.Phase}: AMR left a location without PLC", by); return new(true, $"{state.Phase}: left"); }
        Output(r, station, DoneValue(state.Phase), state.Phase, PlcSignalNames.TransferCompleted);
        Event(r, "RCS_PLAN_LEFT", $"{station} {state.Phase}: AMR left; AGV_TranferCompleted = {DoneValue(state.Phase)}, waiting for PLC_MissionCompleted = 2", by);
        return new(true, $"{state.Phase}: left, waiting for the PLC completion");
    }

    /// <summary>Records the pick / drop, completes the step and frees the port. Returns why it was refused, or null.</summary>
    private async Task<string?> HandOverAsync(Guid legId, LegPhase phase, ConfirmationSource source, string actor, CancellationToken ct)
    {
        var leg = await uow.ExecuteAsync(t => routing.GetLegAsync(legId, t), ct);
        if (leg is null) return "The leg does not exist.";
        if (phase == LegPhase.Drop && leg.PickConfirmedAt is null) return $"The completion of the pick at {leg.SourceLocationCode} is still missing";
        var location = Station(leg, phase);
        var handover = phase == LegPhase.Pick
            ? await engine.ConfirmPickAsync(legId, source, actor, null, ct)
            : await engine.ConfirmDropAsync(legId, source, actor, null, ct);
        if (handover.Outcome == EventOutcome.Rejected) return handover.Message;
        await uow.ExecuteAsync(async t =>
        {
            if (await repo.GetStateAsync(legId, phase, t) is { Stage: LegTriggerStage.AwaitCompletion } s) s.Complete(clock.UtcNow);
            return 0;
        }, ct);
        try { await stations.ConfirmAgvExitedForLegAsync(legId, location, ct); }
        catch (AppException e) { logger.LogWarning("The port of {Station} could not be released after the handover: {Reason}. {EventCode}", location, e.Message, "RCS_PLAN_PORT_NOT_RELEASED"); }
        return null;
    }

    // ================================================================================ PLC signals
    /// <summary>A SIMULATED PLC → WCS value of a station. NULL = no running plan waits at this station (the signal is handled as before).</summary>
    public async Task<SignalEntry?> OnSignalAsync(string station, string location, string signal, int value, CancellationToken ct = default)
    {
        if (signal is not (PlcSignalNames.Ready or PlcSignalNames.MissionCompleted)) return null;
        var found = await uow.ExecuteAsync<(Running R, LegTriggerState S)?>(async t =>
        {
            foreach (var s in await repo.OpenStatesAsync(t))
                if (await RunningAsync(s.LegId, t) is { } r && string.Equals(Station(r.Leg, s.Phase), location, StringComparison.OrdinalIgnoreCase) && s.Stage != LegTriggerStage.AwaitArrival)
                    return (r, s);
            return null;
        }, ct);
        if (found is not { } f) return null;
        return await ProcessSignalAsync(f.R, f.S, station, location, signal, value, true, ct);
    }

    /// <summary>
    /// A value read from the PHYSICAL PLC. It is taken only when a step at this station waits for exactly this signal and the value changed AFTER that step began (a value left over from an earlier cycle is never
    /// accepted). False = nothing waits for it (yet); the caller offers it again.
    /// </summary>
    public async Task<bool> TryRealSignalAsync(string station, string location, string signal, int value, DateTimeOffset changedAt, CancellationToken ct = default)
    {
        if (value == 0 || simulation.Active) return false;
        // CR-107 (project owner, as the test app): the errors the PLC may report at any moment of an active step
        if ((value == 10 || value == 1 && signal == PlcSignalNames.MissionCompleted) && await PlcErrorAsync(location, signal, value, changedAt, ct)) return true;
        if (signal is not (PlcSignalNames.Ready or PlcSignalNames.MissionCompleted)) return false;
        var waiting = signal == PlcSignalNames.Ready ? LegTriggerStage.AwaitPermission : LegTriggerStage.AwaitCompletion;
        var found = await uow.ExecuteAsync<(Running R, LegTriggerState S)?>(async t =>
        {
            foreach (var s in await repo.OpenStatesAsync(t))
                if (s.Stage == waiting && await RunningAsync(s.LegId, t) is { } r && r.Plan.RealPlc != RealPlcModes.Off && string.Equals(Station(r.Leg, s.Phase), location, StringComparison.OrdinalIgnoreCase)
                    && changedAt >= ((signal == PlcSignalNames.Ready ? s.ArrivedAt : s.PermittedAt) ?? DateTimeOffset.MaxValue))
                    return (r, s);
            return null;
        }, ct);
        if (found is not { } f) return false;
        var entry = await ProcessSignalAsync(f.R, f.S, station, location, signal, value, false, ct);
        return entry.Result == "Accepted";
    }

    private async Task<SignalEntry> ProcessSignalAsync(Running running, LegTriggerState current, string station, string location, string signal, int value, bool simulated, CancellationToken ct)
    {
        var phase = current.Phase; var legId = running.Leg.Id; var orderId = running.Order.Id;
        var source = simulated ? PlcSignalNames.Actor : RealActor;
        SignalEntry Log(string result, string code, string detail, string? expected = null)
        {
            plcEvents.Log(result == "Rejected" ? WCS.Domain.Plc.PlcLogLevel.Warning : WCS.Domain.Plc.PlcLogLevel.Info, null, station, simulated ? "SIM_SIGNAL" : "PLAN_SIGNAL",
                $"PLC -> WCS {signal} = {value} ({result} {code}) [{(simulated ? "simulated" : "physical PLC")}, process plan]",
                WCS.Application.Logging.LogArgs.Of(("signal", signal), ("value", value), ("direction", "PlcToWcs"), ("result", result), ("resultCode", code), ("orderId", orderId.ToString()), ("step", phase.ToString()), ("simulated", simulated)));
            logger.Log(result == "Rejected" ? LogLevel.Warning : LogLevel.Information, "RCS plan signal {Signal} = {Value} at {Station}: {Result} {Code} {Detail}. {EventCode}", signal, value, station, result, code, detail, "RCS_PLAN_SIGNAL");
            var entry = new SignalEntry(0, clock.UtcNow, station, signal, value.ToString(), "PlcToWcs", result, code, detail, expected, orderId, null, $"{phase}");
            return simulated ? registers.Add(entry) : entry;
        }
        if (value == 0) return Log("Ignored", "SIGNAL_OFF", "Signal back to 0; no step depends on it");
        if (simulated && !(simulation.Active && simulation.RealAmrConfirmed && running.Plan.AllowSimulatedPlcInReal))
            return Log("Rejected", "SIMULATION_NOT_CONFIRMED_FOR_REAL", "Simulated PLC signals drive a Real order only while the simulation is switched on with the real AMR confirmation and the process plan allows it");

        var waiting = signal == PlcSignalNames.Ready ? LegTriggerStage.AwaitPermission : LegTriggerStage.AwaitCompletion;
        if (current.Stage != waiting) return Log("Rejected", "SIGNAL_NOT_EXPECTED", $"WCS is in step {current.Stage} and does not wait for {signal}");
        var expected = signal == PlcSignalNames.Ready ? ReadyValue(phase) : 2;
        // CR-107 (project owner, as the test app): error 10 latches the station (AGV_ 0, Mission_Feedback 10); PLC_MissionCompleted = 1 after the AMR left = failed PLC evaluation (0 / 0, the rack is checked)
        if (value == 10)
        {
            await uow.ExecuteAsync(async t =>
            {
                if (await RunningAsync(legId, t) is not { } r || await repo.GetStateAsync(legId, phase, t) is not { } s || s.Stage != waiting) return 0;
                FaultCore(r, s, station, $"{signal} = 10", source, false);
                return 0;
            }, ct);
            return Log("Accepted", "MISSION_FAILED", "The PLC reports error 10: the station is latched (0 / 10) until an Admin resets it", expected.ToString());
        }
        if (value == 1 && signal == PlcSignalNames.MissionCompleted)
        {
            var failed = await uow.ExecuteAsync(async t =>
            {
                if (await RunningAsync(legId, t) is not { } r || await repo.GetStateAsync(legId, phase, t) is not { } s || s.Stage != waiting) return false;
                s.Fail($"{TypeANote}: PLC_MissionCompleted = 1 (PLC evaluation failed)", clock.UtcNow);
                Clear(r, station, phase, 0);
                Event(r, "PLC_MISSION_FAILED", $"{station} {phase}: PLC_MissionCompleted = 1; AGV_ and Mission_Feedback set to 0, inventory not updated, the rack position is checked", source);
                return true;
            }, ct);
            if (failed) await engine.AbortPlannedAsync(orderId, false, $"PLC_EVALUATION_FAILED at {station}", source, ct);
            if (simulated) registers.SetRegister(station, 0);
            return Log("Accepted", "MISSION_FAILED", "The PLC reports a failed evaluation: AGV_ / Mission_Feedback set to 0, the order goes to reconciliation", expected.ToString());
        }
        if (value != expected) return Log("Rejected", "WRONG_VALUE", $"{signal} = {value} received, {expected} expected: WCS keeps waiting", expected.ToString());

        if (signal == PlcSignalNames.Ready)
        {   // the decision and the continueTask request are saved together; the request is then sent once
            var manual = false;
            var accepted = await uow.ExecuteAsync(async t =>
            {
                if (await RunningAsync(legId, t) is not { } r || await repo.GetStateAsync(legId, phase, t) is not { Stage: LegTriggerStage.AwaitPermission } s) return false;
                if (await plans.ManualTriggerAsync(t))
                {   // CR-107: manual trigger mode - the operator releases the AMR
                    s.AwaitTrigger(clock.UtcNow);
                    Event(r, "RCS_PLAN_MANUAL_TRIGGER_WAITING", $"{location} {phase}: {signal} = {value}; waits for the operator to let the AMR in", source);
                    manual = true;
                    return true;
                }
                await ReleaseAsync(r, s, location, source, $"{signal} = {value}", t);
                return true;
            }, ct);
            if (!accepted) return Log("Duplicate", "ALREADY_RECEIVED", "This step already received its signal");
            if (manual) return Log("Accepted", "WAITING_OPERATOR", "The PLC permits; the operator lets the AMR in (manual trigger mode)", expected.ToString());
            var sent = await SendContinueAsync(running, phase, ct);
            return Log("Accepted", "STEP_CONFIRMED", sent is null ? "SHADOW: continueTask not sent" : $"continueTask taskSeq {Part(running, phase).TaskSeq}: {sent.Outcome}{(sent.Message is { Length: > 0 } m ? " - " + m : "")}", expected.ToString());
        }

        // mission completed = 2: the pick / drop is recorded, then the port is released (the AMR already left)
        if (await HandOverAsync(legId, phase, simulated ? ConfirmationSource.Simulator : ConfirmationSource.Plc, source, ct) is { } refused) return Log("Rejected", "HANDOVER_REFUSED", refused, "2");
        // CR-107 (project owner, as the test app): the cycle of the station ends with AGV_ = 0 and Mission_Feedback = 0
        await uow.ExecuteAsync(async t => { Clear(running, station, phase, 0); Event(running, "RCS_PLAN_CLEARED", $"{station} {phase}: AGV_ = 0, Mission_Feedback = 0", source); return 0; }, ct);
        if (simulated) registers.SetRegister(station, 0);
        return Log("Accepted", "MISSION_COMPLETED", $"{phase} recorded", "2");
    }

    public const string RealActor = "PLC";

    // ================================================================================ Admin (when a callback or the PLC did not come)
    /// <summary>"arrived" / "left": the Admin saw it on site. "retry": wait again for the PLC after a reported error. Nothing is sent to the RCS for "arrived" / "retry" at a PLC station.</summary>
    public async Task<LegPlanView> ManualAsync(ActorInfo actor, Guid legId, LegPhase phase, string action, string? reason, CancellationToken ct = default)
    {
        // CR-127: an Operator may end a step (cancel / reset after a fault); every other manual action stays for Administrators
        if (!actor.IsAdmin && !(actor.Role == WCS.Domain.Users.UserRole.Operator && action is "cancel" or "reset")) throw AppException.Forbidden("RCS_DIAG_ADMIN_ONLY", "This is for Administrators only.");
        var why = string.IsNullOrWhiteSpace(reason) ? throw AppException.Validation("REASON_REQUIRED", "A reason is required.") : reason.Trim();
        if (action is "cancel" or "reset")
        {   // CR-107: the operator ends the step: the RCS task is cancelled, AGV_ / Mission_Feedback = 0, the order is cancelled (nothing picked) or goes to reconciliation
            var stage = await uow.ExecuteAsync(async t => await RunningAsync(legId, t) is { } r0 ? (await StateAsync(r0, phase, t)).Stage : (LegTriggerStage?)null, ct)
                        ?? throw AppException.Rejected("RCS_PLAN_NOT_RUNNING", "This leg has no running process plan.");
            var allowed = action == "reset" ? stage == LegTriggerStage.Failed
                : stage is LegTriggerStage.AwaitArrival or LegTriggerStage.AwaitPermission or LegTriggerStage.AwaitManualTrigger or LegTriggerStage.Paused or LegTriggerStage.Failed;
            if (!allowed) throw AppException.Rejected("RCS_PLAN_ACTION_INVALID", $"'{action}' is not possible in step {stage}.");
            await AbortAsync(legId, phase, $"{(action == "cancel" ? "CANCELLED" : "RESET")} by {actor.Username}: {why}", "Admin " + actor.Username, ct);
            logger.LogWarning("RCS plan manual {Action} of the {Phase} of leg {LegId} by {User}: {Reason}; {Message}. {EventCode}", action, phase, legId, actor.Username, why, "RCS task cancelled, AGV_ / Mission_Feedback = 0", "RCS_PLAN_MANUAL");
            return await ViewAsync(legId, ct) ?? throw AppException.Rejected("RCS_PLAN_NOT_RUNNING", "This leg has no running process plan.");
        }
        Running? running = null; var send = false; var hand = false;
        var message = await uow.ExecuteAsync(async t =>
        {
            var r = await RunningAsync(legId, t) ?? throw AppException.Rejected("RCS_PLAN_NOT_RUNNING", "This leg has no running process plan.");
            running = r;
            var state = await StateAsync(r, phase, t);
            var by = "Admin " + actor.Username;
            var plc = await HasPlcAsync(Station(r.Leg, phase), t);
            PlanCallbackResult done;
            if (action == "arrived") done = await ArriveCoreAsync(r, state, by, plc, t);
            else if (action == "left") done = await LeftCoreAsync(r, state, by, plc, t);
            else if (action == "retry" && state.Stage == LegTriggerStage.Failed) { state.Retry(why, clock.UtcNow); done = new(true, "Waiting for the PLC again"); }
            else if (action == "trigger" && state.Stage == LegTriggerStage.AwaitManualTrigger)
            {   // CR-107: manual trigger mode
                await ReleaseAsync(r, state, Station(r.Leg, phase), by, "the operator let the AMR in (manual trigger)", t);
                done = new(true, "continueTask requested");
            }
            else if (action == "continue" && state.Stage == LegTriggerStage.Paused)
            {   // CR-107: the operator lets the step go on although the station dropped its request
                state.Resume($"RESUMED by {actor.Username}: {why}", clock.UtcNow);
                memory.AcceptLoss(state.Id);
                done = new(true, "The step goes on");
            }
            else throw AppException.Rejected("RCS_PLAN_ACTION_INVALID", $"'{action}' is not possible in step {state.Stage}.");
            if (!done.Applied) throw AppException.Rejected("RCS_PLAN_ACTION_INVALID", done.Message);
            send = !plc && action == "arrived" || action == "trigger"; hand = !plc && action == "left";
            Event(r, "RCS_PLAN_MANUAL", $"{phase} {action} by {actor.Username}: {why}", by);
            return done.Message;
        }, ct);
        if (send) await SendContinueAsync(running!, phase, ct);
        if (hand) await HandOverAsync(legId, phase, ConfirmationSource.Operator, actor.Username, ct);
        logger.LogWarning("RCS plan manual {Action} of the {Phase} of leg {LegId} by {User}: {Reason}; {Message}. {EventCode}", action, phase, legId, actor.Username, why, message, "RCS_PLAN_MANUAL");
        return (await ViewAsync(legId, ct))!;
    }

    public Task<LegPlanView?> ViewAsync(Guid legId, CancellationToken ct = default) => uow.ExecuteAsync<LegPlanView?>(async t =>
    {
        if (await routing.GetLegAsync(legId, t) is not { } leg || await routing.GetOrderAsync(leg.OrderId, t) is not { } order || order.ExecutionMode != ExecutionMode.Real) return null;
        if (await repo.GetAsync(order.ProcessCode, t) is not { } row) return null;
        if (await plans.ResolveAsync(row, t) is not { } plan) return null;
        var states = await repo.ListStatesAsync(legId, t);
        if (states.Count == 0 && !row.Enabled) return null;
        var session = await integrationRepo.GetSessionByRequestCodeAsync(leg.AgvRequestCode, t);
        var phases = new List<LegPlanStateView>();
        foreach (var phase in new[] { LegPhase.Pick, LegPhase.Drop })
        {
            var s = states.FirstOrDefault(x => x.Phase == phase);
            var station = (phase == LegPhase.Pick ? leg.SourceLocationCode : leg.DestinationLocationCode) ?? "";
            var seq = plan.At(phase, station).TaskSeq;
            var c = await integrationRepo.GetContinueAsync(leg.AgvRequestCode, TriggerPrefix + seq, t);
            var wait = order.IsTerminal || leg.IsTerminal ? null : Waiting(new Running(order, leg, plan), phase, s, phase == LegPhase.Drop ? states.FirstOrDefault(x => x.Phase == LegPhase.Pick) : null);
            phases.Add(new(phase.ToString(), (s?.Stage ?? LegTriggerStage.AwaitArrival).ToString(), station, s?.ArrivedAt, s?.ArrivedBy, s?.PermittedAt, s?.PermittedBy, s?.LeftAt, s?.LeftBy,
                s?.CompletedAt, s?.Note, seq, c?.State.ToString(), c?.Id, c?.ResponseMessage, c?.BlockReason, wait?.Seconds, wait is { } w && w.Seconds >= w.Limit));
        }
        return new LegPlanView(leg.Id, order.Id, order.ProcessCode, plan.TaskTyp, leg.AgvRequestCode, session?.RcsTaskId, phases);
    }, ct);

    // ================================================================================ CR-107 (project owner: "as the test app")
    /// <summary>The PLC values the station is told at the end of a step: AGV_ = 0 and Mission_Feedback = the given value.</summary>
    private void Clear(Running r, string station, LegPhase phase, int feedback)
    {
        Output(r, station, 0, phase, PlcSignalNames.RequestTransfer);
        Output(r, station, feedback, phase, PlcSignalNames.Feedback);
    }

    /// <summary>Latches the station: AGV_ = 0, Mission_Feedback = 10, the step stops until an Admin resets it. Staged in the caller's unit of work.</summary>
    private void FaultCore(Running r, LegTriggerState s, string station, string note, string by, bool safety)
    {
        s.Fail($"{FaultNote}: {note}", clock.UtcNow);
        Clear(r, station, s.Phase, 10);
        Event(r, safety ? "PLC_SAFETY_FAULT" : "PLC_FAULT_LATCHED", $"{station} {s.Phase}: {note}; AGV_ = 0, Mission_Feedback = 10 until an Admin resets the station", by);
        logger.LogError("PLC fault at {Station}: {Note}. {EventCode}", station, note, safety ? "PLC_SAFETY_FAULT" : "PLC_FAULT_LATCHED");
    }

    /// <summary>The step each running planned leg is at: the pick until it is completed, then the drop. The state may not exist yet (nothing has happened on the step).</summary>
    private async Task<List<(Running R, LegPhase Phase, LegTriggerState? S)>> ActiveStepsAsync(CancellationToken t)
    {
        var list = new List<(Running, LegPhase, LegTriggerState?)>();
        foreach (var id in await routing.ListOpenOrderIdsAsync(200, t))
        {
            if (await routing.GetOrderAsync(id, t) is not { ExecutionMode: ExecutionMode.Real } order) continue;
            var leg = order.Legs.OrderByDescending(l => l.Sequence).FirstOrDefault(l => !l.IsTerminal);
            if (leg is null || leg.AgvTaskCode is null || leg.DestinationLocationCode is null) continue;
            if (await plans.EnabledAsync(order.ProcessCode, t) is not { } plan) continue;
            var r = new Running(order, leg, plan);
            var pick = await repo.GetStateAsync(leg.Id, LegPhase.Pick, t);
            if (pick is not { Stage: LegTriggerStage.Completed }) { list.Add((r, LegPhase.Pick, pick)); continue; }
            list.Add((r, LegPhase.Drop, await repo.GetStateAsync(leg.Id, LegPhase.Drop, t)));
        }
        return list;
    }

    private static bool BeforeTrigger(LegTriggerStage stage) => stage is LegTriggerStage.AwaitArrival or LegTriggerStage.AwaitPermission or LegTriggerStage.AwaitManualTrigger or LegTriggerStage.Paused;

    /// <summary>
    /// An error value of the PHYSICAL PLC at a station with an active step. 10: the station is latched (0 / 10). PLC_MissionCompleted = 1 before the AMR was let in: the RCS task is cancelled and the
    /// station cleared (0 / 0); while the AMR is in the station: latched (0 / 10) with a safety warning. After the AMR left the step that waits for the signal handles it. False = nothing to do here.
    /// </summary>
    private async Task<bool> PlcErrorAsync(string location, string signal, int value, DateTimeOffset changedAt, CancellationToken ct)
    {
        var found = await uow.ExecuteAsync<(Guid LegId, LegPhase Phase, LegTriggerStage Stage)?>(async t =>
        {
            foreach (var (r, phase, s) in await ActiveStepsAsync(t))
                if (r.Plan.RealPlc != RealPlcModes.Off && string.Equals(Station(r.Leg, phase), location, StringComparison.OrdinalIgnoreCase) && changedAt >= r.Leg.CreatedAt
                    && (s?.Stage ?? LegTriggerStage.AwaitArrival) is not (LegTriggerStage.Completed or LegTriggerStage.Failed))
                    return (r.Leg.Id, phase, s?.Stage ?? LegTriggerStage.AwaitArrival);
            return null;
        }, ct);
        if (found is not { } f || value == 1 && f.Stage == LegTriggerStage.AwaitCompletion) return false;
        if (value == 10 || f.Stage == LegTriggerStage.Continuing)
        {
            var safety = value == 1;
            await uow.ExecuteAsync(async t =>
            {
                if (await RunningAsync(f.LegId, t) is not { } r) return 0;
                var s = await StateAsync(r, f.Phase, t);
                if (s.Stage is LegTriggerStage.Completed or LegTriggerStage.Failed) return 0;
                FaultCore(r, s, location, $"{signal} = {value}{(safety ? " " + InStation : "")}", RealActor, safety);
                return 0;
            }, ct);
            return true;
        }
        await AbortAsync(f.LegId, f.Phase, $"{TypeANote}: PLC_MissionCompleted = 1 before the AMR was let in", RealActor, ct);
        return true;
    }

    /// <summary>Cancels the RCS task of the leg, clears the station (0 / 0) and ends the order: cancelled when nothing was picked, otherwise reconciliation (the rack position is unknown).</summary>
    private async Task AbortAsync(Guid legId, LegPhase phase, string note, string by, CancellationToken ct)
    {
        var info = await uow.ExecuteAsync<(Guid OrderId, string Code, string? TaskId)?>(async t =>
        {
            if (await RunningAsync(legId, t) is not { } r) return null;
            var session = await integrationRepo.GetSessionByRequestCodeAsync(r.Leg.AgvRequestCode, t);
            return (r.Order.Id, r.Leg.AgvRequestCode, session?.RcsTaskId);
        }, ct);
        if (info is not { } x) return;
        var cancel = guard.Check().Allowed ? await rcsClient.CancelTaskAsync(x.Code, x.TaskId, ct) : new RcsCallResult(RcsCallOutcome.Unknown, null, guard.Check().Code);
        var cancelOrder = false;
        await uow.ExecuteAsync(async t =>
        {
            if (await RunningAsync(legId, t) is not { } r) return 0;
            var s = await StateAsync(r, phase, t);
            var station = Station(r.Leg, phase);
            if (await HasPlcAsync(station, t)) Clear(r, station, phase, 0);
            cancelOrder = phase == LegPhase.Pick && s.PermittedAt is null && r.Leg.PickConfirmedAt is null && !r.Leg.RackOnAgv;
            s.Fail(note, clock.UtcNow);
            Event(r, "RCS_PLAN_ABORTED", $"{station} {phase}: {note}; cancelTask {cancel.Outcome}{(cancel.Message is { Length: > 0 } m ? " - " + m : "")}; AGV_ / Mission_Feedback = 0", by);
            return 0;
        }, ct);
        logger.LogWarning("Planned order of leg {LegId} aborted at {Station}: {Note}. {EventCode}", legId, phase, note, "RCS_PLAN_ABORTED");
        await engine.AbortPlannedAsync(x.OrderId, cancelOrder && cancel.Outcome == RcsCallOutcome.Accepted, note, by, ct);
    }

    // ================================================================================ CR-124 (project owner 2026-12-03)
    private sealed record CancelTarget(Guid OrderId, Guid LegId, string RequestCode, string? TaskId);

    /// <summary>
    /// CR-124: the one "Cancel order" button. No RCS task (or a simulator order): cancelled in WCS as before. An RCS task (each direction of an exchange): cancelTask is sent first.
    /// The AMR was not let into a station and holds no rack: cancelled in WCS only when the RCS accepted every cancelTask (reservations released, stations told 0 / 0);
    /// refused or unknown: nothing changes in WCS and the caller gets the error. The AMR was let in or holds the rack: after cancelTask the order goes to reconciliation.
    /// CR-130 (project owner 2026-12-06): force = the person confirmed on the RCS or at the site that the AMR does not run the task. Then a refused or unknown cancelTask
    /// still cancels the order in WCS (reservations released, stations told 0 / 0), with the event ORDER_CANCEL_FORCED and a warning. Without force nothing changes.
    /// </summary>
    public async Task<OrderDto> CancelOrderAsync(Guid orderId, string reason, string user, CancellationToken ct = default, bool force = false)
    {
        var why = string.IsNullOrWhiteSpace(reason) ? "Cancelled by operator" : reason.Trim();
        var by = "Admin " + user;
        var found = await uow.ExecuteAsync<(List<Guid> Orders, List<CancelTarget> Tasks, bool InStation)?>(async t =>
        {
            var order = await routing.GetOrderAsync(orderId, t) ?? throw AppException.NotFound("ORDER_NOT_FOUND", "Transport Task not found.");
            if (order.IsTerminal) return null;
            var group = new List<TransportOrder> { order };
            if (order.ExchangeId is { } exchange && await routing.GetExchangePartnerAsync(exchange, order.Id, t) is { IsTerminal: false } partner) group.Add(partner);
            var tasks = new List<CancelTarget>();
            var inStation = false;
            foreach (var o in group.Where(o => o.ExecutionMode == ExecutionMode.Real))   // the simulator keeps the cancel of before
                foreach (var leg in o.Legs.Where(l => !l.IsTerminal && l.AgvTaskCode is not null))
                {
                    var states = await repo.ListStatesAsync(leg.Id, t);
                    inStation |= leg.RackOnAgv || leg.PickConfirmedAt is not null || states.Any(s => s.PermittedAt is not null && s.Stage != LegTriggerStage.Completed);
                    tasks.Add(new(o.Id, leg.Id, leg.AgvRequestCode, (await integrationRepo.GetSessionByRequestCodeAsync(leg.AgvRequestCode, t))?.RcsTaskId));
                }
            return (group.Select(o => o.Id).ToList(), tasks, inStation);
        }, ct);
        if (found is not { } f) return await OrderDtoAsync(orderId, ct);
        if (f.Tasks.Count == 0) return await engine.CancelAsync(orderId, why, user, ct);   // nothing was sent to the RCS: as before

        var results = new List<(CancelTarget Task, RcsCallResult Result)>();
        foreach (var x in f.Tasks)
            results.Add((x, guard.Check().Allowed ? await rcsClient.CancelTaskAsync(x.RequestCode, x.TaskId, ct) : new RcsCallResult(RcsCallOutcome.Unknown, null, guard.Check().Code)));
        string Summary() => string.Join("; ", results.Select(r => $"{r.Task.RequestCode}: cancelTask {r.Result.Outcome}{(r.Result.Message is { Length: > 0 } m ? " - " + m : "")}"));
        var accepted = results.Count(r => r.Result.Outcome == RcsCallOutcome.Accepted);
        var forced = !f.InStation && accepted == 0 && force;
        if (!f.InStation && accepted == 0 && !force)
        {   // the RCS did not cancel anything: WCS keeps the order as it is
            await uow.ExecuteAsync(async t =>
            {
                foreach (var id in f.Orders) routing.Add(new RoutingEvent(id, null, null, "ORDER_CANCEL_REFUSED", Cut($"{why} by {user}: {Summary()}; the order is NOT cancelled", 1000), by, clock.UtcNow));
                return 0;
            }, ct);
            logger.LogWarning("Cancel of order {OrderId} by {User} refused: {Detail}. {EventCode}", orderId, user, Summary(), "ORDER_CANCEL_REFUSED");
            throw AppException.Rejected("RCS_CANCEL_NOT_ACCEPTED", $"The RCS did not accept the cancellation ({Summary()}). The order is not cancelled in WCS.");
        }
        // every task cancelled and no AMR in a station: cancelled; otherwise (AMR in a station, rack on the AMR, or only part of an exchange cancelled) a person checks
        var cancel = forced || (!f.InStation && accepted == results.Count);
        var note = $"{(forced ? "CANCELLED_FORCED" : cancel ? "CANCELLED" : "CANCEL_RECONCILE")} by {user}: {why}";
        if (forced)
        {   // CR-130: the RCS did not confirm; the person confirmed that the AMR does not run the task
            await uow.ExecuteAsync(async t =>
            {
                foreach (var id in f.Orders) routing.Add(new RoutingEvent(id, null, null, "ORDER_CANCEL_FORCED", Cut($"{why} by {user}: {Summary()}; cancelled in WCS without the RCS confirmation, the AMR was checked not to run the task", 1000), by, clock.UtcNow));
                return 0;
            }, ct);
            logger.LogWarning("Order {OrderId} cancelled by {User} although the RCS did not confirm: {Detail}. {EventCode}", orderId, user, Summary(), "RCS_CANCEL_FORCED");
        }
        await uow.ExecuteAsync(async t =>
        {
            foreach (var x in f.Tasks)
            {
                if (await RunningAsync(x.LegId, t) is not { } r) continue;
                foreach (var s in await repo.ListStatesAsync(x.LegId, t))
                {
                    if (s.Stage is LegTriggerStage.Completed or LegTriggerStage.Failed) continue;
                    var station = Station(r.Leg, s.Phase);
                    if (s.ArrivedAt is not null && await HasPlcAsync(station, t)) Clear(r, station, s.Phase, 0);   // CR-107: the station that was told is cleared
                    s.Fail(note, clock.UtcNow);
                }
                Event(r, "RCS_PLAN_ABORTED", $"{note}; {Summary()}; AGV_ / Mission_Feedback = 0", by);
            }
            return 0;
        }, ct);
        logger.LogWarning("Order {OrderId} cancelled by {User} with the RCS: {Detail}; {Result}. {EventCode}", orderId, user, Summary(), cancel ? "cancelled" : "reconciliation", "ORDER_CANCEL_WITH_RCS");
        await engine.EndAfterRcsCancelAsync(f.Orders, cancel, Cut($"{note} ({Summary()})", 900), by, ct);
        return await OrderDtoAsync(orderId, ct);
    }

    private static string Cut(string text, int max) => text.Length > max ? text[..max] : text;

    private Task<OrderDto> OrderDtoAsync(Guid id, CancellationToken ct) => uow.ExecuteAsync(async t =>
    {
        var o = await routing.GetOrderAsync(id, t) ?? throw AppException.NotFound("ORDER_NOT_FOUND", "Transport Task not found.");
        return o.ToDto(await routing.ListTransactionsAsync(false, null, id, 50, t));
    }, ct);

    /// <summary>
    /// A new PLC_MissionRequest of a station (PHYSICAL PLC). A step that has not let the AMR in yet is paused when the station no longer asks for what started it (1 at the station the rack is taken
    /// from, 2 at a station that asked for a rack); an operator lets it go on or cancels it. Nothing is sent here.
    /// </summary>
    public async Task RequestChangedAsync(string location, int value, CancellationToken ct = default)
    {
        if (simulation.Active) return;
        await uow.ExecuteAsync(async t =>
        {
            foreach (var (r, phase, s) in await ActiveStepsAsync(t))
            {
                if (!string.Equals(Station(r.Leg, phase), location, StringComparison.OrdinalIgnoreCase) || r.Plan.RealPlc == RealPlcModes.Off) continue;
                if ((s?.Stage ?? LegTriggerStage.AwaitArrival) is not (LegTriggerStage.AwaitArrival or LegTriggerStage.AwaitPermission or LegTriggerStage.AwaitManualTrigger)) continue;
                int? want = phase == LegPhase.Pick
                    ? string.Equals(r.Order.RequestLocationCode, location, StringComparison.OrdinalIgnoreCase) ? 1 : null
                    : !r.Plan.SkipReceiveRequest && await HasPlcAsync(location, t) ? 2 : null;
                if (want is not { } expected || value == expected) continue;
                var state = s ?? await StateAsync(r, phase, t);
                if (memory.LossAccepted(state.Id)) continue;
                var note = $"REQUEST_LOST: PLC_MissionRequest = {value}, {expected} expected";
                state.Pause(note, clock.UtcNow);
                Event(r, "REQUEST_LOST_DURING_STEP", $"{location} {phase}: {note}; the AMR is not let in until an operator decides", RealActor);
                logger.LogWarning("PLC request lost at {Station}: {Note}. {EventCode}", location, note, "REQUEST_LOST_DURING_STEP");
            }
            return 0;
        }, ct);
    }

    /// <summary>
    /// Without the last "left" callback: an RCS task status 9 (completed) some seconds after the drop was released counts as the AMR having left (as the test app does in the real mode).
    /// </summary>
    public async Task<int> ExitByStatusAsync(Func<string, CancellationToken, Task<RcsTaskInfo>> query, CancellationToken ct = default)
    {
        var after = TimeSpan.FromSeconds(Math.Max(0, routeOptions.Value.ExitByStatusSeconds));
        var due = await uow.ExecuteAsync(async t => (await ActiveStepsAsync(t))
            .Where(x => x.Phase == LegPhase.Drop && x.S is { Stage: LegTriggerStage.Continuing, PermittedAt: { } at } && clock.UtcNow - at >= after)
            .Select(x => (x.R.Leg.Id, x.R.Leg.AgvRequestCode)).ToList(), ct);
        var done = 0;
        foreach (var (legId, code) in due)
        {
            if (!memory.Ask(legId, clock.UtcNow, TimeSpan.FromSeconds(1))) continue;
            var info = await query(code, ct);
            ObserveStatus(legId, LegPhase.Drop, code, info);
            if (info.Status != RcsTaskStatus.Completed) continue;
            var hand = false; var applied = false;
            await uow.ExecuteAsync(async t =>
            {
                if (await RunningAsync(legId, t) is not { } r || await repo.GetStateAsync(legId, LegPhase.Drop, t) is not { Stage: LegTriggerStage.Continuing } s) return 0;
                var plc = await HasPlcAsync(Station(r.Leg, LegPhase.Drop), t);
                var res = await LeftCoreAsync(r, s, "RCS taskStatus 9", plc, t);
                applied = res.Applied; hand = res.Applied && !plc;
                if (applied) Event(r, "RCS_PLAN_LEFT_BY_STATUS", $"{Station(r.Leg, LegPhase.Drop)} Drop: no 'left' callback; the RCS reports the task completed (9)", "RCS");
                return 0;
            }, ct);
            if (hand) await HandOverAsync(legId, LegPhase.Drop, ConfirmationSource.Rcs, "RCS", ct);
            if (applied) done++;
        }
        return done;
    }

    /// <summary>How long the step has waited and the warning limit: the AMR (30 s by default) or the PLC (10 s by default). NULL = nothing measurable.</summary>
    private (int Seconds, int Limit)? Waiting(Running r, LegPhase phase, LegTriggerState? s, LegTriggerState? pick)
    {
        var stage = s?.Stage ?? LegTriggerStage.AwaitArrival;
        var o = routeOptions.Value;
        DateTimeOffset? since = stage switch
        {
            LegTriggerStage.AwaitArrival => phase == LegPhase.Pick ? r.Leg.CreatedAt : pick?.LeftAt,
            LegTriggerStage.AwaitPermission => s?.ArrivedAt,
            LegTriggerStage.AwaitCompletion => s?.LeftAt,
            _ => null,
        };
        var limit = stage == LegTriggerStage.AwaitArrival ? o.AgvWaitWarningSeconds : o.PlcWaitWarningSeconds;
        if (since is null || limit <= 0) return null;
        return ((int)Math.Max(0, (clock.UtcNow - since.Value).TotalSeconds), limit);
    }

    /// <summary>CR-163: log (never act on) what the RCS answered about the task of a waiting step: at once when it changed, again after StatusLogRepeatSeconds when it did not.</summary>
    private void ObserveStatus(Guid legId, LegPhase phase, string requestCode, RcsTaskInfo info)
    {
        var o = routeOptions.Value;
        if (!memory.Observe($"{legId}:{phase}", $"{info.Status}|{info.AgvCode}", clock.UtcNow, TimeSpan.FromSeconds(Math.Max(1, o.StatusLogRepeatSeconds)))) return;
        logger.LogInformation("RCS task status of leg {LegId} {Phase} (request {RequestCode:l}): status {Status}, AMR {Agv:l}, RCS task {RcsTask:l}. {EventCode}",
            legId, phase, requestCode, info.Status, info.AgvCode ?? "-", info.RcsTaskCode ?? "-", "RCS_TASK_STATUS_OBSERVED");
    }

    /// <summary>CR-163: while a step waits for the "left" callback, ask the RCS about the task now and then and LOG the answer. Read only; nothing is decided from it.</summary>
    public async Task<int> ProbeWaitingAsync(Func<string, CancellationToken, Task<RcsTaskInfo>> query, CancellationToken ct = default)
    {
        var every = routeOptions.Value.StatusProbeSeconds;
        if (every <= 0) return 0;
        var due = await uow.ExecuteAsync(async t => (await ActiveStepsAsync(t))
            .Where(x => x.S is { Stage: LegTriggerStage.Continuing, PermittedAt: not null } && !Shadow(x.R.Plan))
            .Select(x => (x.R.Leg.Id, x.Phase, x.R.Leg.AgvRequestCode)).ToList(), ct);
        var n = 0;
        foreach (var (legId, phase, code) in due)
        {
            if (!memory.Probe($"{legId}:{phase}", clock.UtcNow, TimeSpan.FromSeconds(every))) continue;
            try { ObserveStatus(legId, phase, code, await query(code, ct)); n++; }
            catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogWarning(ex, "The RCS task status of leg {LegId} {Phase} could not be read. {EventCode}", legId, phase, "RCS_TASK_STATUS_PROBE_FAILED"); }
        }
        return n;
    }

    /// <summary>CR-163: what the RCS fleet and the PLC station looked like when a step has waited too long after continueTask. Text for the log only.</summary>
    private async Task<string> StallContextAsync(Running r, LegPhase phase, CancellationToken t)
    {
        var station = Station(r.Leg, phase);
        string amr = "no AMR code on the leg";
        if (r.Leg.RobotCode is { Length: > 0 } code)
        {
            var s = (await fleet.ListAsync(fleetQuery.Source, t)).FirstOrDefault(x => x.RobotCode == code);
            amr = s is null ? $"AMR {code}: not in the last fleet answer"
                : $"AMR {code}: status {s.Status ?? "-"}, stop {s.Stop ?? "-"}, exclType {s.ExclType ?? "-"}, battery {s.Battery ?? "-"}, position ({s.PosX ?? "-"},{s.PosY ?? "-"}) map {s.MapCode ?? "-"}, pod {s.PodCode ?? "-"}, last seen {s.LastSeenAt:HH:mm:ss}Z";
        }
        var port = (await routing.ListLinkedPortsAsync(t)).FirstOrDefault(p => string.Equals(p.LocationCode, station, StringComparison.OrdinalIgnoreCase));
        var plc = port is null ? "no PLC port" : string.Join(", ", (await repo.ListSignalsAsync(t)).Where(x => string.Equals(x.Station, port.Id, StringComparison.OrdinalIgnoreCase))
            .GroupBy(x => x.Signal).Select(g => g.OrderByDescending(x => x.ChangedAt).First()).Select(x => $"{x.Signal}={x.Value} (since {x.ChangedAt:HH:mm:ss}Z)"));
        return $"{amr}; PLC {station}: {plc}";
    }

    /// <summary>A warning, once per step, when the AMR or the PLC keeps a step waiting longer than the limit. Nothing is changed or sent.</summary>
    public Task WarnOverdueAsync(CancellationToken ct = default) => uow.ExecuteAsync(async t =>
    {
        foreach (var (r, phase, s) in await ActiveStepsAsync(t))
        {
            if (s is { Stage: LegTriggerStage.Continuing, PermittedAt: { } permitted } && !Shadow(r.Plan))
            {   // CR-163: the AMR was let go on and has not left: warning, then error, with the AMR and the station as they are now
                var waited = (int)Math.Max(0, (clock.UtcNow - permitted).TotalSeconds);
                var (warn, crit) = (routeOptions.Value.ContinueWaitWarningSeconds, routeOptions.Value.ContinueWaitCriticalSeconds);
                foreach (var (limit, code, error) in new[] { (crit, "WAIT_AFTER_CONTINUE_CRITICAL", true), (warn, "WAIT_AFTER_CONTINUE_WARNING", false) })
                {
                    if (limit <= 0 || waited < limit || !memory.Warn(r.Leg.Id, phase.ToString(), code)) continue;
                    var context = await StallContextAsync(r, phase, t);
                    Event(r, code, $"{Station(r.Leg, phase)} {phase}: continueTask was accepted {waited} s ago and the AMR has not left; {context}", "WCS");
                    if (error) logger.LogError("Step {Phase} of {Station}: the AMR has not left {Seconds} s after continueTask. {Context:l} {EventCode}", phase, Station(r.Leg, phase), waited, context, code);
                    else logger.LogWarning("Step {Phase} of {Station}: the AMR has not left {Seconds} s after continueTask. {Context:l} {EventCode}", phase, Station(r.Leg, phase), waited, context, code);
                    break;   // the error level includes the warning: one entry per pass is enough
                }
            }
            var pick = phase == LegPhase.Drop ? await repo.GetStateAsync(r.Leg.Id, LegPhase.Pick, t) : null;
            if (Waiting(r, phase, s, pick) is not { } w || w.Seconds < w.Limit) continue;
            var stage = (s?.Stage ?? LegTriggerStage.AwaitArrival).ToString();
            if (!memory.Warn(r.Leg.Id, phase.ToString(), stage)) continue;
            var what = stage == nameof(LegTriggerStage.AwaitArrival) ? "the AMR" : "the PLC";
            Event(r, "WAIT_TIMEOUT_WARNING", $"{Station(r.Leg, phase)} {phase}: waiting for {what} for more than {w.Limit} s ({stage})", "WCS");
            logger.LogWarning("Step {Phase} of {Station} waits for {What} for more than {Limit} s. {EventCode}", phase, Station(r.Leg, phase), what, w.Limit, "WAIT_TIMEOUT_WARNING");
        }
        return 0;
    }, ct);

    // ================================================================================ CR-127 (project owner 2026-12-04): the station board
    private static string? ClearAction(LegTriggerStage stage) => stage switch
    {
        LegTriggerStage.Failed => "reset",
        LegTriggerStage.AwaitArrival or LegTriggerStage.AwaitPermission or LegTriggerStage.AwaitManualTrigger or LegTriggerStage.Paused => "cancel",
        LegTriggerStage.Completed => null,
        _ => "cancelOrder",   // the AMR is in the station: cancelTask, then the order needs reconciliation (CR-124)
    };

    /// <summary>CR-127: every PLC station with what WCS last read and wrote, the step running there and what the one button would do. Read only.</summary>
    public Task<IReadOnlyList<StationBoardRow>> StationBoardAsync(CancellationToken ct = default) => uow.ExecuteAsync<IReadOnlyList<StationBoardRow>>(async t =>
    {
        var signals = (await repo.ListSignalsAsync(t)).GroupBy(x => (x.Station.ToUpperInvariant(), x.Signal)).ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.ChangedAt).First().Value);
        // what the register holds: the newest value WCS really sent (or, in shadow, would have sent)
        var writes = (await repo.RecentWritesAsync(300, t)).Where(w => w.State is PlcWriteState.Sent or PlcWriteState.Shadow).OrderByDescending(w => w.UpdatedAt).ThenByDescending(w => w.CreatedAt).ToList();
        int? Read(string station, string signal) => signals.TryGetValue((station.ToUpperInvariant(), signal), out var v) ? v : null;
        int? Written(string station, params string[] names) => writes.FirstOrDefault(w => string.Equals(w.Station, station, StringComparison.OrdinalIgnoreCase) && names.Contains(w.Signal))?.Value;
        var steps = await ActiveStepsAsync(t);
        var rows = new List<StationBoardRow>();
        // CR-145: the declared role of a station (CNC / QC), read only, only to draw the label; no rule of the order engine reads it
        var roles = (await locations.ListAsync(t)).Where(l => l.StationRole is StationRole.CncStation or StationRole.AutoQcStation).ToDictionary(l => l.Code.ToUpperInvariant(), l => l.StationRole!.Value.ToString());
        string? RoleOf(string? code) => code is not null && roles.TryGetValue(code.ToUpperInvariant(), out var r) ? r : null;
        foreach (var port in (await routing.ListLinkedPortsAsync(t)).Where(p => p.LocationCode is not null).OrderBy(p => p.PlcId).ThenBy(p => p.Id))
        {
            var step = steps.FirstOrDefault(x => string.Equals(Station(x.R.Leg, x.Phase), port.LocationCode, StringComparison.OrdinalIgnoreCase));
            var (request, ready, done) = (Read(port.Id, PlcSignalNames.MissionRequest), Read(port.Id, PlcSignalNames.Ready), Read(port.Id, PlcSignalNames.MissionCompleted));
            var (agv, feedback) = (Written(port.Id, PlcSignalNames.RequestTransfer, PlcSignalNames.TransferCompleted), Written(port.Id, PlcSignalNames.Feedback));
            if (step.R is not { } r)
            {
                rows.Add(new(port.Id, port.PlcId, port.LocationCode!, request, ready, done, agv, feedback, null, null, null, null, null, null, feedback == 10 ? "Error" : "Idle", null, null, false, false, null, RoleOf(port.LocationCode)));
                continue;
            }
            var s = step.S;
            var stage = s?.Stage ?? LegTriggerStage.AwaitArrival;
            var pick = step.Phase == LegPhase.Drop ? await repo.GetStateAsync(r.Leg.Id, LegPhase.Pick, t) : null;
            var wait = Waiting(r, step.Phase, s, pick);
            var state = stage switch
            {
                LegTriggerStage.Failed => s!.Note?.StartsWith(FaultNote, StringComparison.Ordinal) == true ? "Fault" : "Failed",
                LegTriggerStage.Paused => "RequestLost",
                LegTriggerStage.AwaitManualTrigger => "ManualTrigger",
                _ => "Running",
            };
            rows.Add(new(port.Id, port.PlcId, port.LocationCode!, request, ready, done, agv, feedback, r.Order.Id, r.Order.RequestKey, r.Order.ProcessCode, r.Leg.Id, step.Phase.ToString(),
                stage.ToString(), state, s?.Note, wait?.Seconds, wait is { } w && w.Seconds >= w.Limit, s?.Note?.Contains(InStation, StringComparison.Ordinal) == true, ClearAction(stage), RoleOf(port.LocationCode)));
        }
        return rows;
    }, ct);

    /// <summary>
    /// CR-127: the one button of a station ("Cancel and reset 0 / 0"), for an Operator or an Admin, after confirming the site is safe. A failed or latched step is reset, a step the AMR has not entered
    /// is cancelled (both: cancelTask, AGV_ / Mission_Feedback = 0, CR-107); with the AMR in the station the order is cancelled with the RCS and goes to reconciliation (CR-124).
    /// </summary>
    public async Task<StationBoardRow?> ClearStationAsync(ActorInfo actor, string station, string? reason, CancellationToken ct = default)
    {
        if (actor.Role is not (WCS.Domain.Users.UserRole.Admin or WCS.Domain.Users.UserRole.Operator)) throw AppException.Forbidden("FORBIDDEN", "Only an Operator or an Admin clears a station.");
        var why = string.IsNullOrWhiteSpace(reason) ? throw AppException.Validation("REASON_REQUIRED", "A reason is required.") : reason.Trim();
        var id = (station ?? "").Trim();
        var row = (await StationBoardAsync(ct)).FirstOrDefault(x => string.Equals(x.Station, id, StringComparison.OrdinalIgnoreCase))
                  ?? throw AppException.NotFound("STATION_NOT_FOUND", $"Station {id} is not a PLC station.");
        if (row.Action is null || row.LegId is not { } leg || row.OrderId is not { } order)
            throw AppException.Rejected("STATION_NOTHING_TO_CLEAR", $"Station {row.Station} has no step to cancel or reset.");
        if (row.Action == "cancelOrder") await CancelOrderAsync(order, $"{why} (station {row.Station})", actor.Username, ct);
        else await ManualAsync(actor, leg, Enum.Parse<LegPhase>(row.Phase!), row.Action, $"{why} (station {row.Station})", ct);
        logger.LogWarning("Station {Station} cleared by {User} ({Action}): {Reason}. {EventCode}", row.Station, actor.Username, row.Action, why, "STATION_CLEARED");
        return (await StationBoardAsync(ct)).FirstOrDefault(x => string.Equals(x.Station, id, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The steps an operator should look at: a manual trigger, a paused step (request lost), a latched or failed station, a step waiting too long.</summary>
    public Task<IReadOnlyList<PlanAttention>> AttentionAsync(CancellationToken ct = default) => uow.ExecuteAsync<IReadOnlyList<PlanAttention>>(async t =>
    {
        var list = new List<PlanAttention>();
        foreach (var (r, phase, s) in await ActiveStepsAsync(t))
        {
            var pick = phase == LegPhase.Drop ? await repo.GetStateAsync(r.Leg.Id, LegPhase.Pick, t) : null;
            var wait = Waiting(r, phase, s, pick);
            string? kind = s?.Stage switch
            {
                LegTriggerStage.AwaitManualTrigger => "ManualTrigger",
                LegTriggerStage.Paused => "RequestLost",
                LegTriggerStage.Failed => s.Note?.StartsWith(FaultNote, StringComparison.Ordinal) == true ? "Fault" : "Failed",
                _ => null,
            };
            if (kind is null && wait is { } w && w.Seconds >= w.Limit) kind = "Overdue";
            if (kind is null) continue;
            list.Add(new PlanAttention(r.Leg.Id, r.Order.Id, r.Order.RequestKey, r.Order.ProcessCode, phase.ToString(), Station(r.Leg, phase), kind, (s?.Stage ?? LegTriggerStage.AwaitArrival).ToString(),
                s?.Note, wait?.Seconds, s?.Note?.Contains(InStation, StringComparison.Ordinal) == true));
        }
        return list;
    }, ct);
}

/// <summary>CR-127: one PLC station on the station board of the operations page. Values are what WCS last read / wrote; Action = what the one button does (null = nothing to clear).</summary>
public sealed record StationBoardRow(string Station, string PlcId, string Location, int? Request, int? Ready, int? Completed, int? Agv, int? Feedback,
    Guid? OrderId, string? RequestKey, string? ProcessCode, Guid? LegId, string? Phase, string? Stage, string State, string? Note, int? WaitSeconds, bool Overdue, bool Safety, string? Action, string? StationRole = null);

/// <summary>CR-107: a step an operator should look at.</summary>
public sealed record PlanAttention(Guid LegId, Guid OrderId, string RequestKey, string ProcessCode, string Phase, string Station, string Kind, string Stage, string? Note, int? WaitSeconds, bool Safety);
