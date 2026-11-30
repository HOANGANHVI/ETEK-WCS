using System.Text.Json;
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

/// <summary>One side of a leg: the RCS position, the callback that says the AMR arrived there, the sub task to continue and the callback that says it left.</summary>
public sealed record RcsPlanPhase(string PositionCode, string PositionType, string ArriveMethod, string ArrivePosition, string TaskSeq, string LeftMethod, string LeftPosition);

/// <param name="SkipReceiveRequest">The destination station does not have to ask for the rack; being free is enough.</param>
/// <param name="AllowSimulatedPlcInReal">Signals of the PLC SIMULATION may drive this process in Real mode: real AMRs then move on a person's click.</param>
/// <param name="SendAgvCode">Send the AMR code of the WCS AGV (Legacy dispatch). false = the RCS chooses the AMR.</param>
public sealed record RcsPlanDefinition(string TaskTyp, RcsPlanPhase Pick, RcsPlanPhase Drop, bool SkipReceiveRequest = true, bool AllowSimulatedPlcInReal = true, bool SendAgvCode = false);

public sealed record RcsPlanView(string ProcessCode, bool Enabled, RcsPlanDefinition Plan, DateTimeOffset UpdatedAt, string UpdatedBy);

public interface IRcsPlanRepository
{
    Task<IReadOnlyList<ProcessRcsPlan>> ListAsync(CancellationToken ct = default);
    Task<ProcessRcsPlan?> GetAsync(string processCode, CancellationToken ct = default);
    void Add(ProcessRcsPlan plan);
    void Remove(ProcessRcsPlan plan);
    /// <summary>The process code of the order that owns the leg with this request code.</summary>
    Task<(Guid LegId, Guid OrderId, string ProcessCode)?> LegOfRequestCodeAsync(string requestCode, CancellationToken ct = default);
    Task<LegTriggerState?> GetStateAsync(Guid legId, LegPhase phase, CancellationToken ct = default);
    Task<IReadOnlyList<LegTriggerState>> ListStatesAsync(Guid legId, CancellationToken ct = default);
    /// <summary>The states of unfinished Real legs that are not completed, oldest first.</summary>
    Task<IReadOnlyList<LegTriggerState>> OpenStatesAsync(CancellationToken ct = default);
    void Add(LegTriggerState state);
}

/// <summary>CR-083: the RCS plans of the processes: read by the dispatcher and the engine, edited by an Admin.</summary>
public sealed class RcsPlanService(IUnitOfWork uow, IRcsPlanRepository repo, IRoutingRepository routing, IClock clock, IAuditLog audit)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static RcsPlanDefinition Read(ProcessRcsPlan row) => JsonSerializer.Deserialize<RcsPlanDefinition>(row.PlanJson, Json)!;

    /// <summary>The enabled plan of a process; NULL = the process runs as every other one.</summary>
    public async Task<RcsPlanDefinition?> EnabledAsync(string processCode, CancellationToken ct = default) =>
        await repo.GetAsync(processCode, ct) is { Enabled: true } row ? Read(row) : null;

    public async Task<bool> AnyEnabledAsync(CancellationToken ct = default) => (await repo.ListAsync(ct)).Any(x => x.Enabled);

    public async Task<IReadOnlyList<RcsPlanView>> ListAsync(CancellationToken ct = default) =>
        (await repo.ListAsync(ct)).Select(x => new RcsPlanView(x.ProcessCode, x.Enabled, Read(x), x.UpdatedAt, x.UpdatedBy)).ToList();

    public async Task<RcsPlanView> SaveAsync(ActorInfo actor, string processCode, bool enabled, RcsPlanDefinition input, CancellationToken ct = default)
    {
        if (!actor.IsAdmin) throw AppException.Forbidden("RCS_DIAG_ADMIN_ONLY", "RCS plans are for Administrators only.");
        var code = (processCode ?? "").Trim().ToUpperInvariant();
        static AppException Bad(string m) => AppException.Validation("RCS_PLAN_INVALID", m);
        static RcsPlanPhase Clean(RcsPlanPhase? p, string name)
        {
            if (p is null) throw Bad($"The {name} part is missing.");
            var x = new RcsPlanPhase(p.PositionCode?.Trim() ?? "", p.PositionType?.Trim() ?? "", p.ArriveMethod?.Trim() ?? "", p.ArrivePosition?.Trim() ?? "", p.TaskSeq?.Trim() ?? "", p.LeftMethod?.Trim() ?? "", p.LeftPosition?.Trim() ?? "");
            if (x.PositionCode.Length is 0 or > 16) throw Bad($"{name}: positionCode is 1-16 characters.");
            if (!(x.PositionType.Length == 2 && int.TryParse(x.PositionType, out var n) && n is >= 0 and <= 13)) throw Bad($"{name}: the position type is \"00\"-\"13\".");
            if (new[] { x.ArriveMethod, x.ArrivePosition, x.LeftMethod, x.LeftPosition }.Any(v => v.Length is 0 or > 64)) throw Bad($"{name}: both callbacks need a method and a position.");
            if (x.TaskSeq.Length is 0 or > 32) throw Bad($"{name}: taskSeq is 1-32 characters.");
            return x;
        }
        if (input is null) throw Bad("The plan is missing.");
        var taskTyp = input.TaskTyp?.Trim() ?? "";
        if (taskTyp.Length is 0 or > 16) throw Bad("taskTyp is 1-16 characters.");
        var plan = input with { TaskTyp = taskTyp, Pick = Clean(input.Pick, "Pick"), Drop = Clean(input.Drop, "Drop") };
        if (plan.Pick.TaskSeq == plan.Drop.TaskSeq) throw Bad("The pick and the drop continue different sub tasks.");

        var saved = await uow.ExecuteAsync(async t =>
        {
            var process = await routing.GetProcessByCodeAsync(code, t) ?? throw AppException.NotFound("PROCESS_NOT_FOUND", $"Process {code} not found.");
            if (enabled)
            {   // the RCS path of a plan is typed here, so the process must have exactly that one route: one trigger location, one movement, one destination
                var version = await routing.GetPublishedVersionAsync(process.Id, t) ?? throw Bad($"Process {code} has no published version.");
                var full = await routing.GetVersionAsync(version.Id, t);
                var moves = full!.Steps.Where(s => s.Type != RouteStepType.ProcessCompletion).ToList();
                if (process.TriggerLocationCodes.Count != 1 || moves.Count != 1 || moves[0].SourceMode != SourceMode.Request || moves[0].DestinationMode != DestinationMode.Candidates
                    || moves[0].Candidates.Count(c => c.Role == CandidateRole.Destination) != 1)
                    throw Bad($"Process {code} must have exactly one trigger location, one movement from it and one destination.");
            }
            if ((await repo.OpenStatesAsync(t)).Count > 0 && await repo.GetAsync(code, t) is not null)
                foreach (var s in await repo.OpenStatesAsync(t))
                    if (await routing.GetOrderAsync(s.OrderId, t) is { IsTerminal: false } o && o.ProcessCode == code)
                        throw AppException.Conflict("RCS_PLAN_IN_USE", $"Order {o.RequestKey} of {code} is running; the plan is changed after it ended.");
            var row = await repo.GetAsync(code, t);
            if (row is null) { row = new ProcessRcsPlan(code); repo.Add(row); }
            row.Save(enabled, JsonSerializer.Serialize(plan, Json), actor.Username, clock.UtcNow);
            return row;
        }, ct);
        await audit.WriteAsync(new AuditRecord("RCS_PLAN_SAVE", actor.Username, actor.Role.ToString(), "RcsPlan", code, AuditResult.Success,
            $"enabled {enabled}; taskTyp {plan.TaskTyp}; {plan.Pick.PositionCode} (seq {plan.Pick.TaskSeq}) -> {plan.Drop.PositionCode} (seq {plan.Drop.TaskSeq}); simulated PLC in Real {plan.AllowSimulatedPlcInReal}", IpAddress: actor.IpAddress), ct);
        return new RcsPlanView(saved.ProcessCode, saved.Enabled, plan, saved.UpdatedAt, saved.UpdatedBy);
    }
}

/// <summary>CR-083: sends the continueTask of one sub task (taskSeq), once, through the continue outbox.</summary>
public interface IRcsSequenceContinue
{
    Task<RcsCallResult> ContinueSequenceAsync(string requestCode, string taskSeq, string stationCode, CancellationToken ct = default);
}

public sealed record LegPlanStateView(string Phase, string Stage, string Station, DateTimeOffset? ArrivedAt, string? ArrivedBy, DateTimeOffset? PermittedAt, string? PermittedBy, DateTimeOffset? LeftAt, string? LeftBy,
    DateTimeOffset? CompletedAt, string? Note, string TaskSeq, string? ContinueState, Guid? ContinueId, string? ContinueMessage, string? ContinueBlocked);
public sealed record LegPlanView(Guid LegId, Guid OrderId, string ProcessCode, string TaskTyp, string RequestCode, string? RcsTaskId, IReadOnlyList<LegPlanStateView> Phases);

/// <summary>
/// CR-083: the running of a plan in Real mode, in the order the project owner confirmed: arrival callback → WCS asks the PLC (AGV_RequestTranfer 1 / 4) → PLC ready (1 / 2) → continueTask →
/// "left" callback → WCS reports it (AGV_TranferCompleted 3 / 6) → PLC mission completed 2 → the pick / drop is recorded. Nothing times out into success; a value or an event that does not fit the step changes
/// nothing. In this stage the PLC values are those of the PLC SIMULATION: nothing is read from or written to a physical PLC.
/// </summary>
public sealed class RcsPlanHandshake(IUnitOfWork uow, IRcsPlanRepository repo, RcsPlanService plans, IRoutingRepository routing, IRouteEngine engine, StationTransactionService stations, IRcsSequenceContinue continues,
    RcsIntegrationService integration, IRcsIntegrationRepository integrationRepo, PlcSimulationState simulation, PlcHandshakeState registers, IPlcEvents plcEvents, IClock clock, IRcsDispatchGuard guard, ILogger<RcsPlanHandshake> logger)
{
    public const string TriggerPrefix = "seq:";

    private static string Station(TransportLeg leg, LegPhase phase) => phase == LegPhase.Pick ? leg.SourceLocationCode! : leg.DestinationLocationCode!;
    private static RcsPlanPhase Part(RcsPlanDefinition plan, LegPhase phase) => phase == LegPhase.Pick ? plan.Pick : plan.Drop;
    private static int RequestValue(LegPhase p) => p == LegPhase.Pick ? PlcSignalNames.RequestPick : PlcSignalNames.RequestDrop;
    private static int DoneValue(LegPhase p) => p == LegPhase.Pick ? PlcSignalNames.PickDone : PlcSignalNames.DropDone;
    private static int ReadyValue(LegPhase p) => p == LegPhase.Pick ? 1 : 2;

    private sealed record Running(TransportOrder Order, TransportLeg Leg, RcsPlanDefinition Plan);

    private async Task<Running?> RunningAsync(Guid legId, CancellationToken t)
    {
        if (await routing.GetLegAsync(legId, t) is not { } leg || leg.IsTerminal || leg.DestinationLocationCode is null) return null;
        var order = await routing.GetOrderAsync(leg.OrderId, t);
        if (order is null || order.IsTerminal || order.ExecutionMode != ExecutionMode.Real) return null;
        return await plans.EnabledAsync(order.ProcessCode, t) is { } plan ? new Running(order, leg, plan) : null;
    }

    private async Task<LegTriggerState> StateAsync(Running r, LegPhase phase, CancellationToken t)
    {
        if (await repo.GetStateAsync(r.Leg.Id, phase, t) is { } known) return known;
        var state = new LegTriggerState(r.Leg.Id, r.Order.Id, phase, clock.UtcNow);
        repo.Add(state);
        return state;
    }

    private void Event(Running r, string kind, string detail, string source) =>
        routing.Add(new RoutingEvent(r.Order.Id, r.Leg.Id, null, kind, detail.Length > 1000 ? detail[..1000] : detail, source, clock.UtcNow));

    private void Register(string station, int value, LegPhase phase, Guid order, string signal)
    {
        registers.SetRegister(station, value);
        plcEvents.Log(WCS.Domain.Plc.PlcLogLevel.Info, null, station, "SIM_SIGNAL", $"WCS -> PLC {signal} = {value} [simulated, process plan]",
            WCS.Application.Logging.LogArgs.Of(("signal", signal), ("value", value), ("direction", "WcsToPlc"), ("orderId", order.ToString()), ("step", phase.ToString()), ("simulated", true)));
        registers.Add(new SignalEntry(0, clock.UtcNow, station, signal, value.ToString(), "WcsToPlc", "Written", signal == PlcSignalNames.RequestTransfer ? "REQUEST_TRANSFER" : "TRANSFER_COMPLETED",
            $"{phase}: process plan", null, order, null, $"{phase} {(signal == PlcSignalNames.RequestTransfer ? "3-4" : "5-6")}"));
    }

    // ================================================================================ callbacks
    /// <summary>A stored, authenticated callback of a leg. NULL = the leg has no running plan (the callback is handled as before).</summary>
    public async Task<(bool Applied, string Message)?> OnCallbackAsync(Guid legId, string method, string? position, CancellationToken ct = default)
    {
        var result = await uow.ExecuteAsync<(bool, string)?>(async t =>
        {
            if (await RunningAsync(legId, t) is not { } r) return null;
            bool Is(string m, string p) => string.Equals(method, m, StringComparison.OrdinalIgnoreCase) && string.Equals(position, p, StringComparison.OrdinalIgnoreCase);
            foreach (var phase in new[] { LegPhase.Pick, LegPhase.Drop })
            {
                var part = Part(r.Plan, phase);
                var arrive = Is(part.ArriveMethod, part.ArrivePosition); var left = Is(part.LeftMethod, part.LeftPosition);
                if (!arrive && !left) continue;
                var state = await StateAsync(r, phase, t);
                if (arrive) return await ArriveCoreAsync(r, state, "RCS", t);
                return await LeftCoreAsync(r, state, "RCS", t);
            }
            Event(r, "LEG_RCS_CALLBACK", $"{method} at {position ?? "-"} (not a step of the plan)", "RCS");
            return (false, "Not a step of the process plan; recorded only");
        }, ct);
        if (result is { } done) logger.LogInformation("RCS plan callback {Method} at {Position} for leg {LegId}: {Message}. {EventCode}", method, position, legId, done.Item2, "RCS_PLAN_CALLBACK");
        return result;
    }

    private async Task<(bool, string)> ArriveCoreAsync(Running r, LegTriggerState state, string by, CancellationToken t)
    {
        if (state.Stage != LegTriggerStage.AwaitArrival) return (false, $"{state.Phase}: the arrival is already recorded ({state.Stage})");
        if (state.Phase == LegPhase.Drop && (await repo.GetStateAsync(r.Leg.Id, LegPhase.Pick, t))?.Stage is not (LegTriggerStage.AwaitCompletion or LegTriggerStage.Completed or LegTriggerStage.Failed))
        {
            Event(r, "RCS_PLAN_OUT_OF_ORDER", "Arrival at the drop before the AMR left the pick station: nothing is done", by);
            return (false, "The AMR has not left the pick station yet");
        }
        state.Arrived(by, clock.UtcNow);
        var station = Station(r.Leg, state.Phase);
        Register(station, RequestValue(state.Phase), state.Phase, r.Order.Id, PlcSignalNames.RequestTransfer);
        Event(r, "RCS_PLAN_ARRIVED", $"{station} {state.Phase}: AMR arrived; AGV_RequestTranfer = {RequestValue(state.Phase)}, waiting for PLC_ReaddyTranfer = {ReadyValue(state.Phase)}", by);
        return (true, $"{state.Phase}: arrived, waiting for the PLC");
    }

    private async Task<(bool, string)> LeftCoreAsync(Running r, LegTriggerState state, string by, CancellationToken t)
    {
        if (state.Stage != LegTriggerStage.Continuing) return (false, $"{state.Phase}: a departure is not expected in step {state.Stage}");
        var row = await integrationRepo.GetContinueAsync(r.Leg.AgvRequestCode, TriggerPrefix + Part(r.Plan, state.Phase).TaskSeq, t);
        if (row is null || row.State is RcsContinueState.Pending or RcsContinueState.Cancelled)
        {
            Event(r, "RCS_PLAN_OUT_OF_ORDER", $"{state.Phase}: a departure was reported although the continueTask was not sent", by);
            return (false, "The continueTask was not sent yet");
        }
        state.Left(by, clock.UtcNow);
        var station = Station(r.Leg, state.Phase);
        Register(station, DoneValue(state.Phase), state.Phase, r.Order.Id, PlcSignalNames.TransferCompleted);
        Event(r, "RCS_PLAN_LEFT", $"{station} {state.Phase}: AMR left; AGV_TranferCompleted = {DoneValue(state.Phase)}, waiting for PLC_MissionCompleted = 2", by);
        return (true, $"{state.Phase}: left, waiting for the PLC completion");
    }

    // ================================================================================ PLC signals (simulation)
    /// <summary>A PLC → WCS value of a station. NULL = no running plan waits at this station (the signal is handled as before).</summary>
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
        var (running, current) = f;
        var phase = current.Phase; var legId = running.Leg.Id; var orderId = running.Order.Id;

        SignalEntry Log(string result, string code, string detail, string? expected = null)
        {
            plcEvents.Log(result == "Rejected" ? WCS.Domain.Plc.PlcLogLevel.Warning : WCS.Domain.Plc.PlcLogLevel.Info, null, station, "SIM_SIGNAL", $"PLC -> WCS {signal} = {value} ({result} {code}) [simulated, process plan]",
                WCS.Application.Logging.LogArgs.Of(("signal", signal), ("value", value), ("direction", "PlcToWcs"), ("result", result), ("resultCode", code), ("orderId", orderId.ToString()), ("step", phase.ToString()), ("simulated", true)));
            logger.Log(result == "Rejected" ? LogLevel.Warning : LogLevel.Information, "RCS plan signal {Signal} = {Value} at {Station}: {Result} {Code} {Detail}. {EventCode}", signal, value, station, result, code, detail, "RCS_PLAN_SIGNAL");
            return registers.Add(new SignalEntry(0, clock.UtcNow, station, signal, value.ToString(), "PlcToWcs", result, code, detail, expected, orderId, null, $"{phase}"));
        }
        if (value == 0) return Log("Ignored", "SIGNAL_OFF", "Signal back to 0; no step depends on it");
        if (!(simulation.Active && simulation.RealAmrConfirmed && running.Plan.AllowSimulatedPlcInReal))
            return Log("Rejected", "SIMULATION_NOT_CONFIRMED_FOR_REAL", "Simulated PLC signals drive a Real order only while the simulation is switched on with the real AMR confirmation and the process plan allows it");

        var waiting = signal == PlcSignalNames.Ready ? LegTriggerStage.AwaitPermission : LegTriggerStage.AwaitCompletion;
        if (current.Stage != waiting) return Log("Rejected", "SIGNAL_NOT_EXPECTED", $"WCS is in step {current.Stage} and does not wait for {signal}");
        var expected = signal == PlcSignalNames.Ready ? ReadyValue(phase) : 2;
        if (signal == PlcSignalNames.MissionCompleted && value == 1)
        {
            await uow.ExecuteAsync(async t =>
            {
                if (await RunningAsync(legId, t) is not { } r || await repo.GetStateAsync(legId, phase, t) is not { Stage: LegTriggerStage.AwaitCompletion } s) return 0;
                s.Fail("PLC_MissionCompleted = 1", clock.UtcNow);
                Event(r, "PLC_MISSION_FAILED", $"{station} {phase}: {signal} = 1; inventory not updated, an Admin has to check the station", PlcSignalNames.Actor);
                return 0;
            }, ct);
            return Log("Accepted", "MISSION_FAILED", "The PLC reports failure: stopped, inventory unchanged, an Admin has to check the station", "2");
        }
        if (value != expected) return Log("Rejected", value == 10 ? "PLC_ERROR_NOT_DEFINED" : "WRONG_VALUE", $"{signal} = {value} received, {expected} expected: WCS keeps waiting", expected.ToString());

        if (signal == PlcSignalNames.Ready)
        {   // the decision and the continueTask request are saved together; the request is then sent once
            var taskSeq = Part(running.Plan, phase).TaskSeq;
            var accepted = await uow.ExecuteAsync(async t =>
            {
                if (await RunningAsync(legId, t) is not { } r || await repo.GetStateAsync(legId, phase, t) is not { Stage: LegTriggerStage.AwaitPermission } s) return false;
                s.Permitted(PlcSignalNames.Actor, clock.UtcNow);
                await integration.EnqueueSequenceAsync(r.Leg.AgvRequestCode, TriggerPrefix + taskSeq, location, t);
                Event(r, "RCS_PLAN_PERMITTED", $"{station} {phase}: {signal} = {value}; continueTask taskSeq {taskSeq}", PlcSignalNames.Actor);
                return true;
            }, ct);
            if (!accepted) return Log("Duplicate", "ALREADY_RECEIVED", "This step already received its signal");
            // while dispatch is not allowed (recovery) the request stays Pending and the integration pass sends it later
            var sent = guard.Check().Allowed ? await continues.ContinueSequenceAsync(running.Leg.AgvRequestCode, taskSeq, location, ct) : new RcsCallResult(RcsCallOutcome.Unknown, null, guard.Check().Code);
            return Log("Accepted", "STEP_CONFIRMED", $"continueTask taskSeq {taskSeq}: {sent.Outcome}{(sent.Message is { Length: > 0 } m ? " - " + m : "")}", expected.ToString());
        }

        // mission completed = 2: the pick / drop is recorded, then the port is released (the AMR already left)
        if (phase == LegPhase.Drop && running.Leg.PickConfirmedAt is null) return Log("Rejected", "PICK_NOT_RECORDED", $"The completion of the pick at {running.Leg.SourceLocationCode} is still missing: send it first", "2");
        var handover = phase == LegPhase.Pick
            ? await engine.ConfirmPickAsync(legId, ConfirmationSource.Simulator, PlcSignalNames.Actor, null, ct)   // the PLC value is a simulated one
            : await engine.ConfirmDropAsync(legId, ConfirmationSource.Simulator, PlcSignalNames.Actor, null, ct);
        if (handover.Outcome == EventOutcome.Rejected) return Log("Rejected", "HANDOVER_REFUSED", handover.Message, "2");
        await uow.ExecuteAsync(async t =>
        {
            if (await repo.GetStateAsync(legId, phase, t) is { Stage: LegTriggerStage.AwaitCompletion } s) s.Complete(clock.UtcNow);
            return 0;
        }, ct);
        try { await stations.ConfirmAgvExitedForLegAsync(legId, location, ct); }
        catch (AppException e) { logger.LogWarning("The port of {Station} could not be released after the handover: {Reason}. {EventCode}", station, e.Message, "RCS_PLAN_PORT_NOT_RELEASED"); }
        registers.SetRegister(station, 0);
        return Log("Accepted", "MISSION_COMPLETED", $"{phase} recorded", "2");
    }

    // ================================================================================ Admin (when a callback or the PLC did not come)
    /// <summary>"arrived" / "left": the Admin saw it on site. "retry": wait again for the completion after a reported failure. Nothing is sent to the RCS.</summary>
    public async Task<LegPlanView> ManualAsync(ActorInfo actor, Guid legId, LegPhase phase, string action, string? reason, CancellationToken ct = default)
    {
        if (!actor.IsAdmin) throw AppException.Forbidden("RCS_DIAG_ADMIN_ONLY", "This is for Administrators only.");
        var why = string.IsNullOrWhiteSpace(reason) ? throw AppException.Validation("REASON_REQUIRED", "A reason is required.") : reason.Trim();
        var message = await uow.ExecuteAsync(async t =>
        {
            var r = await RunningAsync(legId, t) ?? throw AppException.Rejected("RCS_PLAN_NOT_RUNNING", "This leg has no running process plan.");
            var state = await StateAsync(r, phase, t);
            var by = "Admin " + actor.Username;
            (bool Applied, string Message) done;
            if (action == "arrived") done = await ArriveCoreAsync(r, state, by, t);
            else if (action == "left") done = await LeftCoreAsync(r, state, by, t);
            else if (action == "retry" && state.Stage == LegTriggerStage.Failed) { state.Retry(why, clock.UtcNow); done = (true, "Waiting for the completion again"); }
            else throw AppException.Rejected("RCS_PLAN_ACTION_INVALID", $"'{action}' is not possible in step {state.Stage}.");
            if (!done.Applied) throw AppException.Rejected("RCS_PLAN_ACTION_INVALID", done.Message);
            Event(r, "RCS_PLAN_MANUAL", $"{phase} {action} by {actor.Username}: {why}", by);
            return done.Message;
        }, ct);
        logger.LogWarning("RCS plan manual {Action} of the {Phase} of leg {LegId} by {User}: {Reason}; {Message}. {EventCode}", action, phase, legId, actor.Username, why, message, "RCS_PLAN_MANUAL");
        return (await ViewAsync(legId, ct))!;
    }

    public Task<LegPlanView?> ViewAsync(Guid legId, CancellationToken ct = default) => uow.ExecuteAsync<LegPlanView?>(async t =>
    {
        if (await routing.GetLegAsync(legId, t) is not { } leg || await routing.GetOrderAsync(leg.OrderId, t) is not { } order || order.ExecutionMode != ExecutionMode.Real) return null;
        if (await repo.GetAsync(order.ProcessCode, t) is not { } row) return null;
        var plan = RcsPlanService.Read(row);
        var states = await repo.ListStatesAsync(legId, t);
        if (states.Count == 0 && !row.Enabled) return null;
        var session = await integrationRepo.GetSessionByRequestCodeAsync(leg.AgvRequestCode, t);
        var phases = new List<LegPlanStateView>();
        foreach (var phase in new[] { LegPhase.Pick, LegPhase.Drop })
        {
            var s = states.FirstOrDefault(x => x.Phase == phase); var seq = Part(plan, phase).TaskSeq;
            var c = await integrationRepo.GetContinueAsync(leg.AgvRequestCode, TriggerPrefix + seq, t);
            phases.Add(new(phase.ToString(), (s?.Stage ?? LegTriggerStage.AwaitArrival).ToString(), leg.DestinationLocationCode is null ? "" : Station(leg, phase), s?.ArrivedAt, s?.ArrivedBy, s?.PermittedAt, s?.PermittedBy, s?.LeftAt, s?.LeftBy,
                s?.CompletedAt, s?.Note, seq, c?.State.ToString(), c?.Id, c?.ResponseMessage, c?.BlockReason));
        }
        return new LegPlanView(leg.Id, order.Id, order.ProcessCode, plan.TaskTyp, leg.AgvRequestCode, session?.RcsTaskId, phases);
    }, ct);
}
