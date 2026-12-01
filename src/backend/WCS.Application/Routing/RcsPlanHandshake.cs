using Microsoft.Extensions.Logging;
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
    IRcsDispatchGuard guard, ILogger<RcsPlanHandshake> logger)
{
    public const string TriggerPrefix = "seq:";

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
        Event(r, "RCS_PLAN_ARRIVED", $"{station} {state.Phase}: AMR arrived; AGV_RequestTranfer = {RequestValue(state.Phase)}, waiting for PLC_ReaddyTranfer = {ReadyValue(state.Phase)}", by);
        return new(true, $"{state.Phase}: arrived, waiting for the PLC");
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
        if (value == 0 || simulation.Active || signal is not (PlcSignalNames.Ready or PlcSignalNames.MissionCompleted)) return false;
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
        // Q5: an error reported by the PLC stops the step; an Admin looks at the station
        if (value == 10 && signal == PlcSignalNames.Ready || value is 1 or 10 && signal == PlcSignalNames.MissionCompleted)
        {
            await uow.ExecuteAsync(async t =>
            {
                if (await RunningAsync(legId, t) is not { } r || await repo.GetStateAsync(legId, phase, t) is not { } s || s.Stage != waiting) return 0;
                s.Fail($"{signal} = {value}", clock.UtcNow);
                Event(r, "PLC_MISSION_FAILED", $"{station} {phase}: {signal} = {value}; inventory not updated, an Admin has to check the station", source);
                return 0;
            }, ct);
            return Log("Accepted", "MISSION_FAILED", "The PLC reports an error: stopped, inventory unchanged, an Admin has to check the station", expected.ToString());
        }
        if (value != expected) return Log("Rejected", "WRONG_VALUE", $"{signal} = {value} received, {expected} expected: WCS keeps waiting", expected.ToString());

        if (signal == PlcSignalNames.Ready)
        {   // the decision and the continueTask request are saved together; the request is then sent once
            var accepted = await uow.ExecuteAsync(async t =>
            {
                if (await RunningAsync(legId, t) is not { } r || await repo.GetStateAsync(legId, phase, t) is not { Stage: LegTriggerStage.AwaitPermission } s) return false;
                await ReleaseAsync(r, s, location, source, $"{signal} = {value}", t);
                return true;
            }, ct);
            if (!accepted) return Log("Duplicate", "ALREADY_RECEIVED", "This step already received its signal");
            var sent = await SendContinueAsync(running, phase, ct);
            return Log("Accepted", "STEP_CONFIRMED", sent is null ? "SHADOW: continueTask not sent" : $"continueTask taskSeq {Part(running, phase).TaskSeq}: {sent.Outcome}{(sent.Message is { Length: > 0 } m ? " - " + m : "")}", expected.ToString());
        }

        // mission completed = 2: the pick / drop is recorded, then the port is released (the AMR already left)
        if (await HandOverAsync(legId, phase, simulated ? ConfirmationSource.Simulator : ConfirmationSource.Plc, source, ct) is { } refused) return Log("Rejected", "HANDOVER_REFUSED", refused, "2");
        if (simulated) registers.SetRegister(station, 0);
        return Log("Accepted", "MISSION_COMPLETED", $"{phase} recorded", "2");
    }

    public const string RealActor = "PLC";

    // ================================================================================ Admin (when a callback or the PLC did not come)
    /// <summary>"arrived" / "left": the Admin saw it on site. "retry": wait again for the PLC after a reported error. Nothing is sent to the RCS for "arrived" / "retry" at a PLC station.</summary>
    public async Task<LegPlanView> ManualAsync(ActorInfo actor, Guid legId, LegPhase phase, string action, string? reason, CancellationToken ct = default)
    {
        if (!actor.IsAdmin) throw AppException.Forbidden("RCS_DIAG_ADMIN_ONLY", "This is for Administrators only.");
        var why = string.IsNullOrWhiteSpace(reason) ? throw AppException.Validation("REASON_REQUIRED", "A reason is required.") : reason.Trim();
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
            else throw AppException.Rejected("RCS_PLAN_ACTION_INVALID", $"'{action}' is not possible in step {state.Stage}.");
            if (!done.Applied) throw AppException.Rejected("RCS_PLAN_ACTION_INVALID", done.Message);
            send = !plc && action == "arrived"; hand = !plc && action == "left";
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
            phases.Add(new(phase.ToString(), (s?.Stage ?? LegTriggerStage.AwaitArrival).ToString(), station, s?.ArrivedAt, s?.ArrivedBy, s?.PermittedAt, s?.PermittedBy, s?.LeftAt, s?.LeftBy,
                s?.CompletedAt, s?.Note, seq, c?.State.ToString(), c?.Id, c?.ResponseMessage, c?.BlockReason));
        }
        return new LegPlanView(leg.Id, order.Id, order.ProcessCode, plan.TaskTyp, leg.AgvRequestCode, session?.RcsTaskId, phases);
    }, ct);
}
