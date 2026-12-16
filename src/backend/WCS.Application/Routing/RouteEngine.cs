using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using WCS.Application.Abstractions;
using WCS.Application.RealDispatch;
using WCS.Application.Common;
using WCS.Application.Diagnostics;
using WCS.Application.Fleet;
using WCS.Domain.Common;
using WCS.Domain.Inventory;
using WCS.Domain.Locations;
using WCS.Domain.Routing;

namespace WCS.Application.Routing;

public interface IRouteEngine
{
    Task<StartOrderResult> StartAsync(StartOrderCommand cmd, CancellationToken ct = default);
    /// <summary>Re-evaluates one order (creates the next leg, re-checks waiting conditions). Idempotent.</summary>
    Task AdvanceAsync(Guid orderId, CancellationToken ct = default);
    /// <summary>One scheduler pass: advance every open order and dispatch every leg that still needs an AGV. Idempotent; also the WCS-restart recovery path.</summary>
    Task<int> RunOnceAsync(CancellationToken ct = default);
    Task DispatchLegAsync(Guid legId, CancellationToken ct = default);
    Task<EventResult> ConfirmPickAsync(Guid legId, ConfirmationSource source, string? user, string? eventKey = null, CancellationToken ct = default);
    Task<EventResult> ConfirmDropAsync(Guid legId, ConfirmationSource source, string? user, string? externalRackId = null, CancellationToken ct = default);
    /// <summary>CR-050: the AGV system says it cannot go on with a leg. No approved rule says what follows, so it is only recorded on the order: no state, inventory or reservation changes.</summary>
    Task ReportLegProblemAsync(Guid legId, string code, string detail, CancellationToken ct = default);
    Task<OrderDto> CancelAsync(Guid orderId, string reason, string? user, CancellationToken ct = default);
    /// <summary>CR-107: ends an order after its RCS task was cancelled by a PLC failure or an operator. cancel = nothing was picked (cancelled); otherwise the rack position is unknown (reconciliation).</summary>
    Task AbortPlannedAsync(Guid orderId, bool cancel, string reason, string actor, CancellationToken ct = default);
    /// <summary>CR-124: ends the orders (one, or both directions of an exchange) after the operator cancelled their RCS tasks: cancel = every task cancelled before the AMR was let in; otherwise reconciliation.</summary>
    Task EndAfterRcsCancelAsync(IReadOnlyList<Guid> orderIds, bool cancel, string reason, string actor, CancellationToken ct = default);
    /// <summary>CR-108: the station that created a waiting order no longer asks.</summary>
    Task<bool> WithdrawRequestAsync(Guid orderId, string station, int value, CancellationToken ct = default);
    /// <summary>CR-042 (OQ-42-08): an Admin confirms that the racks a FAILED order moved may be used again. Moves nothing and changes no inventory.</summary>
    Task<OrderDto> ReleaseRacksAsync(Guid orderId, string reason, string? user, CancellationToken ct = default);
    /// <summary>CR-144: an Admin closes an order that waits for reconciliation (the only exit of that state) after checking the site / the RCS. Moves no rack and changes no stock.</summary>
    Task<OrderDto> CloseReconciliationAsync(Guid orderId, string outcome, string reason, bool confirmed, string? user, CancellationToken ct = default);
    /// <summary>CR-042: queue scopes whose oldest waiting request has waited longer than the configured time. Read only.</summary>
    Task<IReadOnlyList<QueueAlertDto>> QueueAlertsAsync(CancellationToken ct = default);
}

/// <summary>
/// Executes a published Business Process version (CR-010). The engine knows no location name: sources, destinations, priorities and conditions all come
/// from the process snapshot stored on the order. It drives Transport Task -> Leg -> Station Transaction, keeps inventory consistent with the confirmed physical
/// events only, and never changes <c>TaskStateMachine</c> or <c>InventoryService</c> (legs have their own reservations through the same tables).
/// External calls (AGV dispatch) happen outside database transactions.
/// </summary>
public sealed partial class RouteEngine(
    IUnitOfWork uow, IRoutingRepository routing, ILocationRepository locations, IRackRepository racks, IReservationRepository reservations,
    IInventoryTransactionRepository inventoryTx, IAgvRepository agvs, ITransportTaskRepository legacyTasks, RouteConditionEvaluator eval,
    StationTransactionService stations, ILegDispatcher dispatcher, IRcsDispatchGuard guard, IMaintenanceGate maintenance, IExecutionModeGate modeGate, IClock clock, IWcsNotifier notifier,
    IOptions<DispatchOptions> dispatchOptions, IOptions<RouteEngineOptions> routeOptions, ModelGuard modelGuard, ModelGuardThrottle guardThrottle, RackPlacement placement, RcsRobotMapper robotMapper, LegAssignmentThrottle legThrottle, IOptions<RealDispatchOptions> realOptions, ProcessValidator validator, WCS.Application.RcsIntegration.RcsIntegrationService integration, RcsPlanService plans, PlcSimulationState plcSimulation, ILogger<RouteEngine> logger) : IRouteEngine
{
    private const string Wcs = "WCS";
    private const int MaxStepsPerAdvance = 50;

    private static RackStatus StatusOf(RackKind k) => k == RackKind.Full ? RackStatus.Full : RackStatus.Empty;
    private static AgvRole RoleOf(RackKind k) => k == RackKind.Full ? AgvRole.FullRack : AgvRole.EmptyRack;

    private void Event(TransportOrder o, TransportLeg? l, Guid? tx, string kind, string? detail, string source = Wcs) =>
        routing.Add(new RoutingEvent(o.Id, l?.Id, tx, kind, detail is { Length: > 1000 } ? detail[..1000] : detail, source, clock.UtcNow));

    /// <summary>CR-036: writes what the model guards found during this evaluation as routing events (rate limited) and clears the findings.</summary>
    private void FlushGuardEvents(TransportOrder order)
    {
        foreach (var f in modelGuard.Findings)
            if (guardThrottle.ShouldEmit($"{order.Id}|{f.Code}|{f.Detail}", clock.UtcNow))
                Event(order, null, null, "MODEL_GUARD", $"{modelGuard.Mode}: {f.Code} - {f.Detail}");
        modelGuard.ClearFindings();
    }

    // ================================================================================ start

    public async Task<StartOrderResult> StartAsync(StartOrderCommand cmd, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(cmd.RequestKey)) throw AppException.Validation("REQUEST_KEY_REQUIRED", "RequestKey is required.");
        var location = await locations.GetByCodeAsync(cmd.RequestLocationCode, ct)
                       ?? throw AppException.NotFound("LOCATION_NOT_FOUND", $"Location '{cmd.RequestLocationCode}' not found.");

        var id = await uow.ExecuteAsync(async t =>
        {
            await routing.LockQueueAsync("request-key:" + cmd.RequestKey.Trim(), t);   // CR-041: one RequestKey is one request, whichever engine receives it
            if (await routing.GetOrderByRequestKeyAsync(cmd.RequestKey.Trim(), t) is { } existing) return (Guid?)null;   // idempotent
            if (await legacyTasks.GetByRequestKeyAsync(cmd.RequestKey.Trim(), t) is not null)
                throw AppException.Conflict("REQUEST_KEY_IN_USE", "This RequestKey already belongs to a transport task; nothing was created.");
            await maintenance.EnsureOpenAsync(t);   // CR-026 (OQ-1): no new Order during Maintenance (row-locked read in this transaction)
            var mode = await modeGate.ModeForNewWorkAsync(t);   // CR-038
            var real = mode == WCS.Domain.Rcs.ExecutionMode.Real;
            if (cmd.SimulationOnly && real && !await plans.AnyEnabledAsync(t)) throw AppException.Rejected(SimulationCodes.RealMode, SimulationCodes.RealModeMessage);   // CR-041
            var (process, version) = await SelectProcessAsync(cmd, location.Code, t);
            var plan = await plans.EnabledAsync(process.Code, t);   // CR-083
            if (cmd.SimulationOnly && real && plan is not { AllowSimulatedPlcInReal: true }) throw AppException.Rejected(SimulationCodes.RealMode, SimulationCodes.RealModeMessage);
            // CR-083 / CR-086: the PLC values come from the confirmed simulation, or - with the simulation off - from the physical PLC the plan uses
            if (real && plan is not null && !(plcSimulation.Active ? plan.AllowSimulatedPlcInReal && plcSimulation.RealAmrConfirmed : plan.RealPlc != RealPlcModes.Off))
                throw AppException.Rejected("RCS_PLAN_NEEDS_PLC_SIMULATION", "A process with an RCS plan runs in Real mode only with a PLC source: the PLC simulation switched on and confirmed for real AMRs, or the plan set to use the physical PLC (Shadow or Live).");
            var snapshot = ProcessSnapshot.Of(process, version);
            if (real && plan is null)
            {
                // CR-038: a Real order is accepted only when EVERY leg it may need can be sent (template + a positionCode for each location of the process): never half sent, then found unsupported
                var problems = new List<string>();
                if (RealDispatchReadiness.LegTemplateProblem(realOptions.Value) is { } tp) problems.Add(tp);
                var codes = snapshot.Steps.SelectMany(st => st.Candidates.Select(c => c.LocationCode).Append(st.WaitingPositionCode)).Append(location.Code);
                problems.AddRange(RealDispatchReadiness.LegLocationProblems(realOptions.Value, codes));
                if (problems.Count > 0) throw AppException.Rejected("REAL_LEG_MAPPING_INCOMPLETE", "This process cannot be sent to the real RCS yet; nothing was created or sent. " + string.Join(" ", problems.Take(3)));
            }
            var order = TransportOrder.Create(cmd.RequestKey, snapshot, location.Code, cmd.RequestedBy, clock.UtcNow);
            if (process.RequiresReadiness)
            {   // CR-040 (D-12): admission to the official queue = Published + Ready (checked above), version pinned, position given - in this one transaction.
                // One admission at a time, so a later position is never visible before an earlier one.
                await routing.LockQueueAsync("admission", t);
                order.Enqueue(await routing.NextQueueSequenceAsync(t), process.QueueScope, clock.UtcNow);
            }
            order.PinExecutionMode(mode);   // CR-038: the order (and its legs) keep this dispatcher for their whole life
            order.SetCorrelation(DiagnosticContext.CorrelationId ?? DiagnosticContext.NewCorrelationId());   // CR-021
            CorrelationCache.Remember(order.Id, order.CorrelationId);
            routing.Add(order);
            if (cmd.TransactionId is { } txId) await stations.LinkToOrderAsync(txId, order.Id, t);
            Event(order, null, null, "ORDER_CREATED", $"process={process.Code} v{version.Number}");
            if (order.QueueSequence is { } position) Event(order, null, null, "QUEUE_ADMITTED", $"sequence {position}, scope {order.QueueScope ?? "not determined"}");
            return order.Id;
        }, ct);

        if (id is { } oid)
        {
            await AdvanceAsync(oid, ct);
            return new StartOrderResult(await GetDtoAsync(oid, ct), true);
        }
        var dupId = await uow.ExecuteAsync(async t => (await routing.GetOrderByRequestKeyAsync(cmd.RequestKey.Trim(), t))!.Id, ct);
        logger.LogInformation("Duplicate request {RequestKey} returned existing order {OrderId}", cmd.RequestKey, dupId);
        return new StartOrderResult(await GetDtoAsync(dupId, ct), false);
    }

    /// <summary>CR-039: for a process that requires Readiness the device conditions are checked at intake too (an approval can be withdrawn after Ready was set).</summary>
    private async Task<string?> UnmetDeviceConditionAsync(BusinessProcess p, BusinessProcessVersion v, CancellationToken ct)
    {
        if (!p.RequiresReadiness) return null;
        var full = await routing.GetVersionAsync(v.Id, ct) ?? v;
        return (await validator.DeviceConditionsAsync(p, full, ct)).FirstOrDefault()?.Message;
    }

    private async Task<(BusinessProcess, BusinessProcessVersion)> SelectProcessAsync(StartOrderCommand cmd, string locationCode, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(cmd.ProcessCode))
        {
            var p = await routing.GetProcessByCodeAsync(cmd.ProcessCode.Trim().ToUpperInvariant(), ct)
                    ?? throw AppException.NotFound("PROCESS_NOT_FOUND", $"Process '{cmd.ProcessCode}' not found.");
            if (!p.Enabled) throw AppException.Rejected("PROCESS_DISABLED", $"Process {p.Code} is disabled.");
            if (p.ReviewBlocked) throw AppException.Rejected("PROCESS_REVIEW_BLOCKED", $"Process {p.Code} is REVIEW and not approved for execution.");
            var v = await routing.GetPublishedVersionAsync(p.Id, ct) ?? throw AppException.Rejected("PROCESS_NOT_PUBLISHED", $"Process {p.Code} has no published version.");
            if ((routeOptions.Value.EnforceReadiness || p.RequiresReadiness) && v.IsSuspended)
                throw AppException.Rejected("PROCESS_NOT_READY", $"Process {p.Code} v{v.Number} is suspended; the request is not accepted. Publish a new version to use the process again.");   // CR-064
            if (await UnmetDeviceConditionAsync(p, v, ct) is { } unmet)
                throw AppException.Rejected("PROCESS_NOT_READY", $"Process {p.Code} v{v.Number} cannot accept a request: {unmet}");
            if (!p.TriggerLocationCodes.Contains(locationCode, StringComparer.OrdinalIgnoreCase))
                throw AppException.Rejected("LOCATION_NOT_ALLOWED", $"Location {locationCode} cannot start process {p.Code}.");
            return (p, v);
        }
        var found = await routing.FindPublishedAsync(cmd.RequestType, cmd.RackKind, locationCode, ct);
        found = found.Where(x => !x.Process.ReviewBlocked).ToList();
        if (found.Count > 0 && (routeOptions.Value.EnforceReadiness || found.Any(x => x.Process.RequiresReadiness)))
        {   // CR-035 D-12 / CR-039: a process that needs Readiness is matched only when Published + Ready; no other version is substituted
            var ready = found.Where(x => !x.Version.IsSuspended || !(routeOptions.Value.EnforceReadiness || x.Process.RequiresReadiness)).ToList();
            if (ready.Count == 0) throw AppException.Rejected("PROCESS_NOT_READY", $"A process answers a {cmd.RequestType} request at {locationCode} but its version is suspended; the request is not accepted.");
            found = ready;
        }
        if (found.Count == 1 && await UnmetDeviceConditionAsync(found[0].Process, found[0].Version, ct) is { } why)
            throw AppException.Rejected("PROCESS_NOT_READY", $"Process {found[0].Process.Code} cannot accept a request: {why}");
        return found.Count switch
        {
            0 => throw AppException.Rejected("PROCESS_NOT_FOUND", $"No published process answers a {cmd.RequestType} request at {locationCode}."),
            1 => (found[0].Process, found[0].Version),
            _ => throw AppException.Rejected("PROCESS_AMBIGUOUS", $"More than one published process answers a {cmd.RequestType} request at {locationCode}; give an explicit process code."),
        };
    }

    // ================================================================================ diagnostics (CR-021)
    // (the caller enters the frame itself: an AsyncLocal set inside an async helper would not reach the caller)
    private async Task<string?> CorrelationOfOrderAsync(Guid orderId, CancellationToken ct) =>
        await CorrelationCache.GetAsync(orderId, async () => (await routing.GetOrderAsync(orderId, ct))?.CorrelationId);

    private async Task<string?> CorrelationOfLegAsync(Guid legId, CancellationToken ct)
    {
        var leg = await routing.GetLegAsync(legId, ct);
        return leg is null ? null : await CorrelationOfOrderAsync(leg.OrderId, ct);
    }

    // ================================================================================ advance

    public async Task AdvanceAsync(Guid orderId, CancellationToken ct = default)
    {
        using var _frame = DiagnosticContext.Begin(await CorrelationOfOrderAsync(orderId, ct));   // CR-021
        var events = new List<WcsEvent>();
        var continues = new List<(string RequestCode, string? TaskCode, string Destination)>();
        await uow.ExecuteAsync(async t =>
        {
            events.Clear(); continues.Clear();
            var order = await routing.GetOrderAsync(orderId, t);
            if (order is null || order.IsTerminal) return 0;
            await AdvanceCoreAsync(order, continues, t);
            await EnqueueContinuesAsync(continues, t);
            events.Add(new WcsEvent("OrderChanged", new { order.Id, State = order.State.ToString() }));
            return 0;
        }, ct);
        foreach (var c in continues) await TryContinueAsync(c.RequestCode, c.TaskCode, c.Destination, ct);
        await notifier.PublishAsync(events, ct);
        await DispatchPendingAsync(ct);
    }

    /// <summary>The state-machine loop of one order. Runs inside a unit of work; every external effect is only collected.</summary>
    private async Task AdvanceCoreAsync(TransportOrder order, List<(string, string?, string)> continues, CancellationToken ct)
    {
        var now = clock.UtcNow;
        var snap = order.Snapshot;
        if (order.State == OrderState.ReconciliationRequired) return;       // only an Admin decision leaves this state
        if (order.State == OrderState.Created) order.TransitionTo(OrderState.Accepted, "Accepted", WaitKind.None, now);
        if (order.QueueSequence is not null && order.LegCount == 0 && !await QueueReadinessAsync(order, ct)) return;

        for (var guardCount = 0; guardCount < MaxStepsPerAdvance; guardCount++)
        {
            var step = snap.Step(order.CurrentStepKey);
            if (step is null) { FailOrder(order, "STEP_NOT_FOUND"); return; }

            switch (step.Type)
            {
                case RouteStepType.ProcessCompletion:
                    order.TransitionTo(OrderState.Completed, "Process completed", WaitKind.None, now);
                    Event(order, null, null, "ORDER_COMPLETED", null);
                    return;

                case RouteStepType.Condition:
                {
                    var ok = await EvaluateStepConditionsAsync(step, order, ct);
                    var next = ok ? step.NextStepKey : step.AlternativeNextStepKey;
                    Event(order, null, null, "CONDITION_EVALUATED", $"{step.StepKey}={ok} -> {next}");
                    order.MoveToStep(next, now);
                    continue;
                }

                case RouteStepType.Waiting:
                {
                    if (await EvaluateStepConditionsAsync(step, order, ct))
                    {
                        order.MoveToStep(step.NextStepKey, now);
                        if (order.State == OrderState.Waiting) order.TransitionTo(OrderState.InProgress, "Waiting condition met", WaitKind.None, now);
                        Event(order, null, null, "WAIT_CONDITION_MET", step.StepKey);
                        continue;
                    }
                    var lastDest = order.Legs.Where(l => l.State == LegState.Completed).OrderByDescending(l => l.Sequence).FirstOrDefault()?.DestinationLocationCode;
                    var atBuffer = lastDest is not null && await locations.GetByCodeAsync(lastDest, ct) is { Type: LocationType.Buffer or LocationType.ManualBuffer };
                    if (order.State != OrderState.Waiting || order.WaitKind != (atBuffer ? WaitKind.AtBuffer : WaitKind.ConditionNotMet))
                        Event(order, null, null, "ORDER_WAITING", $"{step.StepKey}: {(atBuffer ? "rack stored at buffer " + lastDest : "condition not met")}");
                    order.TransitionTo(OrderState.Waiting, $"Waiting at {step.StepKey}", atBuffer ? WaitKind.AtBuffer : WaitKind.ConditionNotMet, now);
                    return;
                }

                default: // movement step
                {
                    if (order.Legs.FirstOrDefault(l => l.StepKey == step.StepKey && l.State == LegState.Completed) is not null)
                    { order.MoveToStep(step.NextStepKey, now); continue; }

                    var leg = order.Legs.FirstOrDefault(l => l.StepKey == step.StepKey && !l.IsTerminal);
                    if (leg is null)
                    {
                        // CR-026: the FIRST leg of an order (nothing has started yet) is not created during Maintenance; the next legs of an order that already runs are, so it can finish
                        if (order.Legs.Count == 0 && await maintenance.HoldNewWorkAsync(ct)) return;
                        var outcome = await CreateLegAsync(order, step, ct);
                        if (outcome == LegCreation.Continue) continue;   // alternative taken
                        if (outcome != LegCreation.Created) return;      // waiting / failed / reconciliation
                        return;                                           // leg created; dispatch happens next
                    }
                    await ProgressExistingLegAsync(order, leg, step, continues, ct);
                    return;
                }
            }
        }
        FailOrder(order, "ROUTE_STEP_LIMIT");   // defence in depth: validation already refuses loops
    }

    /// <summary>
    /// CR-040 (D-12): a request that was not dispatched yet is Held while its PINNED version is not Ready (or the process can no longer be used), and returns to its own position once
    /// it is Ready again (never dispatched in the same pass). Device conditions are re-checked too. Nothing is cancelled and no inventory changes.
    /// </summary>
    private async Task<bool> QueueReadinessAsync(TransportOrder order, CancellationToken ct)
    {
        var now = clock.UtcNow;
        var p = await routing.GetProcessAsync(order.ProcessId, ct);
        var v = await routing.GetVersionAsync(order.ProcessVersionId, ct);
        string? why = null;
        if (p is null || v is null) why = "The pinned process version no longer exists.";
        else if (!p.Enabled) why = "The process is disabled (OQ-45).";
        else if (v.IsSuspended) why = $"Version {v.Number} is suspended.";   // CR-064
        else if (v.WithdrawnByAdmin) why = $"Version {v.Number} was disabled by an Admin (OQ-45): the request is not dispatched; cancel it and request again.";
        else if (v.State != ProcessConfigState.Published && await routing.GetPublishedVersionAsync(p.Id, ct) is null) why = "The process version was disabled and no version replaces it (OQ-45).";
        else if ((await validator.DeviceConditionsAsync(p, v, ct)).FirstOrDefault() is { } unmet) why = unmet.Message;

        if (why is not null)
        {
            if (!order.QueueHeld) Event(order, null, null, "QUEUE_HELD", $"{why} Position {order.QueueSequence} is kept.");
            order.SetQueueHeld(true, now);
            order.TransitionTo(OrderState.Waiting, why, WaitKind.QueueHeld, now);
            return false;
        }
        if (!order.QueueHeld) return true;
        order.SetQueueHeld(false, now);
        order.TransitionTo(OrderState.Waiting, "Released from hold; waiting for its turn", WaitKind.QueueBehind, now);
        Event(order, null, null, "QUEUE_RESUMED", $"position {order.QueueSequence}");
        return false;   // checked again by the next pass
    }

    /// <summary>
    /// CR-040 (D-13): strict FIFO inside a Queue Ordering Scope. Null = this request may be given resources now. A queued request without a declared scope waits (OQ-54: no scope is
    /// guessed); a request behind an older one of the same scope that still needs resources waits too - also when that older one is blocked or Held (OQ-58: no bypass until decided).
    /// Requests of other scopes are not looked at. The scope stays locked until the transaction that allocates ends.
    /// </summary>
    private async Task<(WaitKind Kind, string Detail)?> QueueBlockAsync(TransportOrder order, CancellationToken ct, Guid? exchangePartner = null)
    {
        if (!routeOptions.Value.FifoQueueEnabled) return null;   // CR-138
        if (order.QueueSequence is not { } position) return null;
        if (order.QueueScope is null)
        {
            if ((await routing.GetProcessAsync(order.ProcessId, ct))?.QueueScope is not { } declared)
                return (WaitKind.QueueScopeUndetermined, "SCOPE_UNDETERMINED: no queue ordering scope is declared for the process; nothing is dispatched until an Admin declares it.");
            order.PinQueueScope(declared, clock.UtcNow);
        }
        await routing.LockQueueAsync(order.QueueScope!, ct);
        var pass = routeOptions.Value.PassOrdersBlockedForResources;
        if (await routing.FindOlderWaitingInScopeAsync(order.QueueScope!, position, ct, exchangePartner, pass) is { } older)
            return (WaitKind.QueueBehind, $"Waiting behind request {older.RequestKey} (position {older.QueueSequence}) of queue scope {order.QueueScope}.");
        // CR-099: an older request that lacks only a source or a destination is passed - unless its resource is there NOW and it only has not been looked at yet (a request that arrives right after a
        // slot or a rack became free must not take it): then this request waits, and the older one takes it in its own pass
        if (pass)
        {
            var blocked = await routing.ListOlderBlockedForResourcesInScopeAsync(order.QueueScope!, position, ct, exchangePartner);
            foreach (var other in blocked)
                if (await CouldProceedNowAsync(other, ct))
                    return (WaitKind.QueueBehind, $"Waiting behind request {other.RequestKey} (position {other.QueueSequence}) of queue scope {order.QueueScope}: its resource is free and it is served first.");
            if (blocked.Count > 0 && (order.State is OrderState.Created or OrderState.Accepted || order.WaitKind == WaitKind.QueueBehind))
                Event(order, null, null, "QUEUE_PASSED_BLOCKED", $"Looked at before request {blocked[0].RequestKey} (position {blocked[0].QueueSequence}): that one waits for a source or a destination and is served first as soon as it has one.");
        }
        return null;
    }

    /// <summary>CR-099: the source rack and a destination of an older, waiting order are usable now (nothing is reserved or changed here).</summary>
    private async Task<bool> CouldProceedNowAsync(TransportOrder other, CancellationToken ct)
    {
        if (other.Snapshot.Step(other.CurrentStepKey) is not { IsMovement: true } step) return false;
        var real = other.ExecutionMode == WCS.Domain.Rcs.ExecutionMode.Real;
        var mc = new ModelContext(other.Snapshot.ProductModelId, real);
        var kind = other.RackKind;
        var source = step.SourceMode switch
        {
            SourceMode.Request => await eval.SourceUsableAsync(other.RequestLocationCode, kind, [], other.Id, ct, mc),
            SourceMode.Candidates => await AnyAsync(step.Sources, async c => !await eval.UntrackedAsync(c.LocationCode, real, ct) && await eval.SourceUsableAsync(c.LocationCode, kind, c.Conditions, other.Id, ct, mc)),
            _ => false,
        };
        if (!source) return false;
        if (step.Resolution != DestinationResolution.BeforePick && !(RequireReceive && step.DestinationMode == DestinationMode.Candidates)) return true;
        return (await ChooseDestinationAsync(other, step, kind, ct)).Code is not null;
    }

    private static async Task<bool> AnyAsync<T>(IEnumerable<T> items, Func<T, Task<bool>> test)
    {
        foreach (var item in items) if (await test(item)) return true;
        return false;
    }

    private async Task<bool> EvaluateStepConditionsAsync(StepSnapshot step, TransportOrder order, CancellationToken ct)
    {
        foreach (var c in step.Conditions)
            if (c.LocationCode is null || !await eval.EvaluateAsync(c, c.LocationCode, order.RackKind, ct, null, order.Id)) return false;
        return true;
    }

    private void FailOrder(TransportOrder order, string reason)
    {
        order.TransitionTo(OrderState.Failed, reason, WaitKind.None, clock.UtcNow);
        Event(order, null, null, "ORDER_FAILED", reason);
    }

    private enum LegCreation { Created, Waiting, Failed, Reconciliation, Continue }

    // -------------------------------------------------------------------------------- leg creation

    private async Task<LegCreation> CreateLegAsync(TransportOrder order, StepSnapshot step, CancellationToken ct)
    {
        var now = clock.UtcNow;
        var kind = order.RackKind;
        modelGuard.ClearFindings();
        var real = order.ExecutionMode == WCS.Domain.Rcs.ExecutionMode.Real;
        var mc = new ModelContext(order.Snapshot.ProductModelId, real);   // CR-036 / CR-089
        var sel = modelGuard.SelectionFor(mc.ProcessModelId);        // null unless Mode = Enforce

        // CR-073: both directions together or neither. CR-121: NULL = no exchange started, but a destination station asks to receive a rack: this rack goes there alone (one AMR, one direction)
        if (order.ExchangeGroup is not null && await StartExchangeAsync(order, step, ct) is { } exchange) return exchange;

        if (await QueueBlockAsync(order, ct) is { } queued)
        {   // CR-040 (D-13): no resource is looked at, so none can be taken ahead of an older request
            if (order.State != OrderState.Waiting || order.WaitKind != queued.Kind) Event(order, null, null, queued.Kind == WaitKind.QueueBehind ? "QUEUE_BEHIND_OLDER" : "QUEUE_SCOPE_UNDETERMINED", queued.Detail);
            order.TransitionTo(OrderState.Waiting, queued.Detail, queued.Kind, now);
            return LegCreation.Waiting;
        }

        // ---- source
        string? sourceCode = null;
        Rack? rack = null;
        switch (step.SourceMode)
        {
            case SourceMode.Request:
                sourceCode = order.RequestLocationCode;
                if (!await eval.SourceUsableAsync(sourceCode, kind, [], order.Id, ct, mc)) { return await NoCandidateAsync(order, step, WaitKind.SourceUnavailable, await eval.SourceBlockerAsync(sourceCode, kind, order.Id, ct, mc), ct); }
                break;
            case SourceMode.Candidates:
                foreach (var c in step.Sources)
                    // CR-089: in the Real mode WCS does not know what stands on a PLC station: a station gives a rack only through its own request, never as a source another order looks for
                    if (!await eval.UntrackedAsync(c.LocationCode, real, ct) && await eval.SourceUsableAsync(c.LocationCode, kind, c.Conditions, order.Id, ct, mc)) { sourceCode = c.LocationCode; break; }
                if (sourceCode is null) return await NoCandidateAsync(order, step, WaitKind.SourceUnavailable, "No usable source candidate", ct);
                break;
            case SourceMode.PreviousDestination:
            {
                var prev = order.Legs.Where(l => l.State == LegState.Completed).OrderByDescending(l => l.Sequence).FirstOrDefault();
                if (prev?.DestinationLocationCode is null || prev.RackId is null) { FailOrder(order, "NO_PREVIOUS_LEG"); return LegCreation.Failed; }
                sourceCode = prev.DestinationLocationCode;
                var storedRack = await racks.GetAsync(prev.RackId.Value, ct);
                var prevLoc = await locations.GetByCodeAsync(sourceCode, ct);
                var guardCode = storedRack is not null && modelGuard.On ? ModelGuard.RackViolation(storedRack, mc.ProcessModelId) : null;   // CR-036
                if (guardCode is not null) modelGuard.Report(guardCode, $"rack {storedRack!.Id} at previous destination {sourceCode}");
                if (storedRack is null || prevLoc is null || storedRack.CurrentLocationId != prevLoc.Id || storedRack.Status == RackStatus.Unknown || (modelGuard.Enforcing && guardCode is not null))
                {
                    // the rack is not where WCS stored it (or it may not be used automatically): never choose another position - reconcile
                    FlushGuardEvents(order);
                    order.TransitionTo(OrderState.ReconciliationRequired, modelGuard.Enforcing && guardCode is not null ? guardCode : "RACK_NOT_AT_PREVIOUS_DESTINATION", WaitKind.None, now);
                    Event(order, null, null, "RECONCILIATION_REQUIRED", $"rack {prev.RackId} is not at {sourceCode}");
                    return LegCreation.Reconciliation;
                }
                rack = storedRack;
                break;
            }
        }

        var srcLoc = (await locations.GetByCodeAsync(sourceCode!, ct))!;
        rack ??= await racks.FindForOrderAsync(order.Id, srcLoc.Id, StatusOf(kind), sel, ct);   // CR-036: filtered only when enforcing; CR-042: never a rack another order owns
        // CR-089: a requesting PLC station is served even when WCS records no rack on it; the record is made only when the leg is really created
        var unrecorded = rack is null && step.SourceMode == SourceMode.Request && await eval.UntrackedAsync(sourceCode!, real, ct);
        if (rack is null && !unrecorded) return await NoCandidateAsync(order, step, WaitKind.SourceUnavailable, $"No unreserved {kind} rack at {sourceCode}", ct);

        if (rack is not null && modelGuard.Mode == ModelIsolationMode.Warn && ModelGuard.RackViolation(rack, mc.ProcessModelId) is { } warnCode) modelGuard.Report(warnCode, $"rack {rack.Id} at {sourceCode}");

        // CR-079: a delivery order does not fetch a rack while a waiting order is about to bring one to its station
        if (RequireReceive && step.DestinationMode == DestinationMode.Request && order.Legs.Count == 0 && await OrderBringingToAsync(order, ct) is { } bringing)
            return await NoCandidateAsync(order, step, WaitKind.DestinationUnavailable, $"RECEIVE_BY_OTHER_ORDER: {bringing.RequestKey} brings a {kind} rack to {order.RequestLocationCode}", ct);

        // ---- destination (BeforePick) or deferred (AfterPick)
        string? destCode = null; bool noBind = false;
        // CR-079: with the receive rule a rack is taken only when its destination is already known and reserved
        if (step.Resolution == DestinationResolution.BeforePick || (RequireReceive && step.DestinationMode == DestinationMode.Candidates))
        {
            (destCode, noBind) = await ChooseDestinationAsync(order, step, kind, ct);
            if (destCode is null) return await NoCandidateAsync(order, step, WaitKind.DestinationUnavailable, await DestinationBlockedAsync(order, step, kind, "No usable destination", ct), ct);
        }

        // CR-046 (F2): an order that has not started takes no destination while the AGV it needs has (or is about to get) a leg that has no destination yet. Otherwise it would hold the slot
        // while that AGV may be carrying the very rack that will need it, and neither could move. Nothing is reserved and the order keeps its queue position. Later legs of a running order are
        // not delayed (waiting there could block a younger order of the same scope that holds a rack).
        if (destCode is not null && order.Legs.Count == 0 && routeOptions.Value.DeferDestinationWhileAgvNeedsOne && !dispatchOptions.Value.IsRcsManaged && await routing.HasLegWithoutDestinationAsync(kind, ct))
        {
            const string why = "AGV_BUSY: the AGV has a leg that still needs a destination; this destination is reserved after it has one.";
            if (order.State != OrderState.Waiting || order.WaitKind != WaitKind.AgvBusy) Event(order, null, null, "ORDER_WAITING", $"{step.StepKey}: {why}");
            order.TransitionTo(OrderState.Waiting, why, WaitKind.AgvBusy, now);
            return LegCreation.Waiting;
        }

        var leg = TransportLeg.Create(order.Id, order.NextLegSequence(), step.StepKey, step.Type, sourceCode, destCode, kind, noBind, now);
        if (rack is null)
        {   // CR-089: the rack the station asked to have taken away
            rack = new Rack(StatusOf(kind), srcLoc.Id, null, null, now);
            racks.Add(rack);
            inventoryTx.Add(new InventoryTransaction(InventoryEventType.InitialStockDeclared, rack.Id, null, srcLoc.Id, leg.Id, null, rack.Status, ConfirmationSource.WcsReconciliation, order.RequestedBy, BindOutcome.NotRequested,
                $"CR-089: {sourceCode} asked for a {kind} rack to be taken away; the stock of a PLC station is not controlled in the Real mode", now));
            Event(order, leg, null, "SOURCE_RACK_RECORDED", sourceCode);
        }
        leg.BindRack(rack.Id, now);
        routing.Add(leg);
        order.Legs.Add(leg);
        reservations.Add(Reservation.ForSourceRack(leg.Id, rack.Id, srcLoc.Id, now));
        srcLoc.Touch(now);
        if (destCode is not null) await ReserveDestinationAsync(leg, destCode, ct);
        FlushGuardEvents(order);   // CR-036 (Warn findings of a leg that was created)
        leg.TransitionTo(LegState.Ready, "Leg ready for dispatch", WaitKind.None, now);
        order.TransitionTo(OrderState.InProgress, $"Leg {leg.Sequence} created", WaitKind.None, now);
        Event(order, leg, null, "LEG_CREATED", $"{leg.SourceLocationCode} -> {leg.DestinationLocationCode ?? "(after pick)"}");
        return LegCreation.Created;
    }

    private async Task<(string? Code, bool NoBind)> ChooseDestinationAsync(TransportOrder order, StepSnapshot step, RackKind kind, CancellationToken ct)
    {
        if (step.DestinationMode == DestinationMode.Request)
            return await eval.DestinationUsableAsync(order.RequestLocationCode, kind, [], order.Id, ct, new ModelContext(order.Snapshot.ProductModelId, order.ExecutionMode == WCS.Domain.Rcs.ExecutionMode.Real)) ? (order.RequestLocationCode, false) : (null, false);
        foreach (var c in step.Destinations)   // already ordered by priority then order; ONLY declared candidates are ever considered
        {
            if (order.ExchangeGroup is not null) { if (!await AskedToReceiveAsync(c.LocationCode, kind, ct)) continue; }   // CR-121: only a station that really asks (2)
            else if (RequireReceive && !await ReceiveAllowedAsync(c.LocationCode, kind, ct) && !await SkipsReceiveAsync(order, ct)) continue;   // CR-079 / CR-083
            if (await eval.DestinationUsableAsync(c.LocationCode, kind, c.Conditions, order.Id, ct, new ModelContext(order.Snapshot.ProductModelId, order.ExecutionMode == WCS.Domain.Rcs.ExecutionMode.Real))) return (c.LocationCode, c.NoBind);
        }
        return (null, false);
    }

    /// <summary>CR-052: the waiting reason when no destination is usable: the headline plus the cause of every candidate. The PORT_HELD prefix only when held ports are the only cause.</summary>
    private async Task<string> DestinationBlockedAsync(TransportOrder order, StepSnapshot step, RackKind kind, string headline, CancellationToken ct)
    {
        var candidates = step.DestinationMode == DestinationMode.Request
            ? [(Code: order.RequestLocationCode, Conditions: (IEnumerable<ConditionSpec>)[])]
            : step.Destinations.Select(c => (Code: c.LocationCode, Conditions: (IEnumerable<ConditionSpec>)c.Conditions)).ToList();
        var blockers = new List<(bool PortHeld, string Reason)>();
        foreach (var c in candidates)
            blockers.Add(RequireReceive && step.DestinationMode == DestinationMode.Candidates && !await ReceiveAllowedAsync(c.Code, kind, ct)
                ? (false, $"{c.Code}: the station has not asked to receive a {kind} rack")   // CR-079
                : await eval.DestinationBlockerAsync(c.Code, kind, c.Conditions, order.Id, ct, new ModelContext(order.Snapshot.ProductModelId, order.ExecutionMode == WCS.Domain.Rcs.ExecutionMode.Real)));
        if (blockers.Count == 0) return $"{headline} - no destination is configured";
        var prefix = blockers.All(b => b.PortHeld) ? RouteConditionEvaluator.PortHeld + " " : "";
        var text = $"{prefix}{headline} - {string.Join("; ", blockers.Select(b => b.Reason))}";
        return text.Length <= 800 ? text : text[..800];
    }

    private async Task ReserveDestinationAsync(TransportLeg leg, string destCode, CancellationToken ct)
    {
        var loc = (await locations.GetByCodeAsync(destCode, ct))!;
        reservations.Add(Reservation.ForDestination(leg.Id, loc.Id, clock.UtcNow));
        loc.Touch(clock.UtcNow);   // concurrent allocations of the last slot conflict on the location row version and one of them re-evaluates
    }

    /// <summary>Applies the step's WaitBehavior when no candidate can be used.</summary>
    private Task<LegCreation> NoCandidateAsync(TransportOrder order, StepSnapshot step, WaitKind wait, string detail, CancellationToken ct)
    {
        var now = clock.UtcNow;
        FlushGuardEvents(order);   // CR-036: why candidates were excluded (model / manual QC)
        switch (step.WaitBehavior)
        {
            case WaitBehavior.Fail:
                FailOrder(order, "NO_CANDIDATE_AVAILABLE");
                return Task.FromResult(LegCreation.Failed);
            case WaitBehavior.Alternative when step.AlternativeNextStepKey is not null:
                Event(order, null, null, "ALTERNATIVE_STEP", $"{step.StepKey} -> {step.AlternativeNextStepKey}: {detail}");
                order.MoveToStep(step.AlternativeNextStepKey, now);
                return Task.FromResult(LegCreation.Continue);
            default:
                if (order.State != OrderState.Waiting || order.WaitKind != wait || order.StateReason != detail) Event(order, null, null, "ORDER_WAITING", $"{step.StepKey}: {detail}");   // a changed cause is recorded too
                order.TransitionTo(OrderState.Waiting, detail, wait, now);
                return Task.FromResult(LegCreation.Waiting);
        }
    }

    // -------------------------------------------------------------------------------- existing leg

    /// <returns>True when the destination was not looked for because an older request of the scope goes first (CR-040).</returns>
    private async Task<bool> ProgressExistingLegAsync(TransportOrder order, TransportLeg leg, StepSnapshot step, List<(string, string?, string)> continues, CancellationToken ct)
    {
        // A leg whose rack is on the AMR and that still has no destination re-evaluates its candidates (WAITING_FOR_DESTINATION semantics).
        if (leg.PickConfirmedAt is not null && leg.DestinationLocationCode is null)
        {
            if (order.ExchangeId is not null) { await AssignExchangeDestinationAsync(order, leg, step, continues, ct); return false; }   // CR-073
            if (await QueueBlockAsync(order, ct) is { } queued) { HoldWithRack(order, leg, step, queued.Detail); return true; }
            var (code, noBind) = await ChooseDestinationAsync(order, step, leg.RackKind, ct);
            if (code is null) { HoldWithRack(order, leg, step, blocked: await DestinationBlockedAsync(order, step, leg.RackKind, WithRackHeadline(step), ct)); return false; }
            leg.SetDestination(code, noBind, clock.UtcNow);
            await ReserveDestinationAsync(leg, code, ct);
            await stations.OpenForLegAsync(order, leg, code, StationOperation.Delivery, ct);
            if (leg.State == LegState.Waiting) leg.TransitionTo(LegState.InProgress, "Destination assigned", WaitKind.None, clock.UtcNow);
            if (order.State == OrderState.Waiting) order.TransitionTo(OrderState.InProgress, "Destination assigned", WaitKind.None, clock.UtcNow);
            Event(order, leg, null, "DESTINATION_ASSIGNED", code);
            continues.Add((leg.AgvRequestCode, leg.AgvTaskCode, code));
        }
        return false;
    }

    /// <summary>The AMR holds the rack and no destination is usable: nothing is stored anywhere, the AGV stays committed, inventory keeps the rack IN_TRANSIT.</summary>
    private static string WithRackHeadline(StepSnapshot step) => step.WaitingPositionCode is { } wp ? $"No destination; AMR waits at {wp} holding the rack" : "No destination; AMR holds the rack";

    private void HoldWithRack(TransportOrder order, TransportLeg leg, StepSnapshot step, string? queueDetail = null, string? blocked = null)
    {
        var now = clock.UtcNow;
        var detail = blocked ?? WithRackHeadline(step);
        if (queueDetail is not null) detail = $"{detail}. {queueDetail}";
        if (leg.State != LegState.Waiting || leg.WaitKind != WaitKind.DestinationUnavailable_AgvHoldingRack) Event(order, leg, null, "WAITING_FOR_DESTINATION", detail);
        leg.TransitionTo(LegState.Waiting, detail, WaitKind.DestinationUnavailable_AgvHoldingRack, now);
        order.TransitionTo(OrderState.Waiting, detail, WaitKind.DestinationUnavailable_AgvHoldingRack, now);
    }

    // ================================================================================ dispatch (PER_AGV)

    public async Task<int> RunOnceAsync(CancellationToken ct = default)
    {
        var ids = await uow.ExecuteAsync(t => routing.ListOpenOrderIdsAsync(200, t), ct);
        foreach (var id in ids) await AdvanceAsync(id, ct);
        await SyncLegRobotsAsync(ct);
        await RecordStalledQueuesAsync(ct);
        return ids.Count;
    }

    public Task<IReadOnlyList<QueueAlertDto>> QueueAlertsAsync(CancellationToken ct = default) => uow.ExecuteAsync(StalledHeadsAsync, ct);

    /// <summary>The oldest waiting request of each scope (requests without a scope form one group), when it has been waiting for at least the configured time.</summary>
    private async Task<IReadOnlyList<QueueAlertDto>> StalledHeadsAsync(CancellationToken ct)
    {
        var minutes = routeOptions.Value.QueueStallWarningMinutes;
        if (minutes <= 0) return [];
        var waiting = new List<(string? Scope, TransportOrder Order)>();
        foreach (var o in await routing.ListWaitingQueuedOrdersAsync(500, ct))
            waiting.Add((o.QueueScope ?? (await routing.GetProcessAsync(o.ProcessId, ct))?.QueueScope, o));
        var now = clock.UtcNow;
        return waiting.GroupBy(x => x.Scope).Select(g => (Scope: g.Key, Head: g.First().Order, Behind: g.Count() - 1))
            .Where(x => now - x.Head.StateEnteredAt >= TimeSpan.FromMinutes(minutes))
            .Select(x => new QueueAlertDto(x.Head.Id, x.Head.RequestKey, x.Head.ProcessCode, x.Scope, x.Head.WaitKind.ToString(), x.Head.StateReason, x.Head.StateEnteredAt,
                (int)(now - x.Head.StateEnteredAt).TotalMinutes, x.Behind))
            .ToList();
    }

    /// <summary>Records the warning once per waiting period of the head. It informs only: the queue order is not changed.</summary>
    private async Task RecordStalledQueuesAsync(CancellationToken ct)
    {
        var added = await uow.ExecuteAsync(async t =>
        {
            var fresh = new List<QueueAlertDto>();
            foreach (var a in await StalledHeadsAsync(t))
            {
                if (await routing.HasOrderEventSinceAsync(a.OrderId, "QUEUE_STALLED", a.WaitingSince, t)) continue;
                var order = (await routing.GetOrderAsync(a.OrderId, t))!;
                Event(order, null, null, "QUEUE_STALLED", $"Waiting {a.Minutes} min at the head of scope {a.Scope ?? "not declared"}; {a.Behind} request(s) behind. {a.Reason}");
                fresh.Add(a);
            }
            return fresh;
        }, ct);
        foreach (var a in added)
            logger.LogWarning("Queue scope {Scope}: request {RequestKey} has been waiting for {Minutes} minutes. {EventCode}", a.Scope ?? "-", a.RequestKey, a.Minutes, "QUEUE_STALLED");
        if (added.Count > 0) await notifier.PublishAsync([new WcsEvent("OrderChanged", new { added[0].OrderId })], ct);
    }

    /// <summary>
    /// CR-028 (RcsManaged): asks the RCS which AMR carries each leg that was sent (queryTaskStatus agvCode) and records it on THAT leg (`RobotCode`, `AssignedAt`). The robot of the Transport Task / Order is never
    /// copied to a leg, AgvId is never set (PER_AGV does not apply), AGV1/AGV2 are never assumed, and a code that is not in the fleet read model is kept and flagged (no AGV is created).
    /// A different AMR reported while the rack is on the AMR is NOT followed (no approved hand-over): the event LEG_ROBOT_CHANGE_REFUSED is recorded and the leg keeps its robot.
    /// </summary>
    public async Task<int> SyncLegRobotsAsync(CancellationToken ct = default)
    {
        if (!dispatchOptions.Value.IsRcsManaged) return 0;
        var o = dispatchOptions.Value; var now = clock.UtcNow; var changed = 0;
        var ids = await uow.ExecuteAsync(t => routing.ListManagedLegIdsToSyncAsync(200, t), ct);
        foreach (var legId in ids)
        {
            var plan = await uow.ExecuteAsync<(string? RobotCode, string AgvRequestCode)?>(async t =>
            {
                var leg = await routing.GetLegAsync(legId, t);
                if (leg is null || leg.IsTerminal || leg.AgvTaskCode is null) return null;
                var ord = await routing.GetOrderAsync(leg.OrderId, t);
                if (ord is null || ord.IsTerminal || ord.State == OrderState.ReconciliationRequired) return null;   // an Order under reconciliation: nothing is updated automatically
                return (leg.RobotCode, leg.AgvRequestCode);
            }, ct);
            if (plan is null) { legThrottle.Forget(legId); continue; }
            var pendingConfirmation = legThrottle.LastRefused(legId) is not null;   // a different AMR was reported: ask again soon to confirm or clear it
            var every = TimeSpan.FromSeconds(Math.Max(1, plan.Value.RobotCode is null || pendingConfirmation ? o.AssignmentCheckSeconds : o.AssignedRecheckSeconds));
            if (!legThrottle.IsDue(legId, now, every)) continue;
            using var _frame = DiagnosticContext.Begin(await CorrelationOfLegAsync(legId, ct));
            RcsTaskInfo? info = null; string? error = null;
            try { info = await dispatcher.QueryAsync(plan.Value.AgvRequestCode, ct); }   // external call outside any transaction
            catch (Exception ex) when (ex is not OperationCanceledException) { error = ex.Message; }
            var failed = info is null || info.Status is RcsTaskStatus.Unknown or RcsTaskStatus.NotFound;
            var wasFailing = legThrottle.WasFailing(legId); var lastRefused = legThrottle.LastRefused(legId); var countBefore = legThrottle.RefusedCount(legId); var completedNoted = legThrottle.CompletedNoted(legId);
            string? refused = null; var refusedCount = 0; var needed = Math.Max(2, o.RobotChangeConfirmChecks);
            var map = failed ? null : await uow.ExecuteAsync(t => robotMapper.MapAsync(info!.AgvCode, t), ct);
            var did = await uow.ExecuteAsync(async t =>
            {
                var leg = await routing.GetLegAsync(legId, t);
                if (leg is null || leg.IsTerminal) return false;
                var order = (await routing.GetOrderAsync(leg.OrderId, t))!;
                if (order.IsTerminal || order.State == OrderState.ReconciliationRequired) return false;
                if (!failed && info!.Status == RcsTaskStatus.Completed && leg.DropConfirmedAt is null && !completedNoted)
                {   // the RCS says the task is done, but the drop was NOT confirmed: that is not a hand-over. Nothing advances; the leg waits for the confirmed drop (see CR-028 section 13)
                    Event(order, leg, null, "LEG_RCS_COMPLETED_WITHOUT_DROP", "The RCS reports the task completed; the drop of the rack has not been confirmed. The leg is not completed and the next leg is not dispatched.", "RCS");
                    completedNoted = true;
                }
                if (failed)
                {
                    if (!wasFailing) Event(order, leg, null, "LEG_ROBOT_SYNC_ERROR", info?.Status.ToString() ?? error, "RCS");   // a synchronisation problem, NOT a failed leg
                    return false;
                }
                var previous = leg.RobotCode;
                switch (leg.RecordRobot(info!.AgvCode, clock.UtcNow))
                {
                    case LegRobotOutcome.Assigned:
                        Event(order, leg, null, "LEG_ROBOT_ASSIGNED", leg.RobotCode, "RCS");
                        if (!map!.InFleet) Event(order, leg, null, "LEG_ROBOT_NOT_IN_FLEET", leg.RobotCode, "RCS");
                        await stations.MarkAgvAssignedForLegAsync(leg.Id, t);
                        // information only: legs of one order are separate RCS tasks; say when the AMR differs from the one of the previous leg (no action is taken)
                        var before = order.Legs.Where(l => l.Sequence < leg.Sequence && l.RobotCode is not null).OrderByDescending(l => l.Sequence).FirstOrDefault();
                        if (before is not null && before.RobotCode != leg.RobotCode)
                            Event(order, leg, null, "LEG_ROBOT_DIFFERS_FROM_PREVIOUS_LEG", $"leg {before.Sequence}: {before.RobotCode} -> leg {leg.Sequence}: {leg.RobotCode}", "RCS");
                        return true;
                    case LegRobotOutcome.Changed:
                        Event(order, leg, null, "LEG_ROBOT_CHANGED", $"{previous} -> {leg.RobotCode}", "RCS");
                        if (!map!.InFleet) Event(order, leg, null, "LEG_ROBOT_NOT_IN_FLEET", leg.RobotCode, "RCS");
                        return true;
                    case LegRobotOutcome.RefusedRackOnAmr:
                        refused = info.AgvCode;
                        refusedCount = (lastRefused == refused ? countBefore : 0) + 1;
                        // 1st sighting: a WARNING only (the answer may be inconsistent / transient). The robot, the rack and the hand-over are not touched.
                        if (refusedCount == 1) Event(order, leg, null, "LEG_ROBOT_CHANGE_REFUSED", $"rack is on {leg.RobotCode}; the RCS reports {refused}. Not followed (no hand-over is approved); it is checked again", "RCS");
                        if (refusedCount >= needed)
                        {   // the RCS repeats the same different AMR while the rack is on the old one: that is the confirmation. Stop, do not guess: an Admin reconciles with the physical reality.
                            Event(order, leg, null, "LEG_ROBOT_CHANGE_CONFIRMED", $"the RCS reported {refused} in {refusedCount} consecutive queries while the rack is on {leg.RobotCode}", "RCS");
                            order.TransitionTo(OrderState.ReconciliationRequired, "RACK_ON_AMR_RCS_REPORTS_OTHER_AMR", WaitKind.None, clock.UtcNow);
                            Event(order, null, null, "RECONCILIATION_REQUIRED", $"leg {leg.Sequence}: the rack is on {leg.RobotCode} but the RCS reports {refused}; RobotCode, rack position and hand-over are NOT updated", "RCS");
                            return true;
                        }
                        return false;
                    default: return false;
                }
            }, ct);
            if (failed) { refused = lastRefused; refusedCount = countBefore; }   // an inconclusive query neither confirms nor clears a sighting
            legThrottle.Checked(legId, now, failed, refused, refusedCount, completedNoted);
            if (did) { changed++; await notifier.PublishAsync([new WcsEvent("OrderChanged", new { legId })], ct); }
        }
        return changed;
    }

    private async Task DispatchPendingAsync(CancellationToken ct)
    {
        var legIds = await uow.ExecuteAsync(t => routing.ListReadyLegIdsAsync(50, t), ct);
        foreach (var id in legIds) await DispatchLegAsync(id, ct);
    }

    public async Task DispatchLegAsync(Guid legId, CancellationToken ct = default)
    {
        using var _frame = DiagnosticContext.Begin(await CorrelationOfLegAsync(legId, ct));   // CR-021
        var link = guard.Check();
        var plan = await uow.ExecuteAsync(async t =>
        {
            var leg = await routing.GetLegAsync(legId, t);
            if (leg is null || leg.IsTerminal || leg.AgvTaskCode is not null) return null;
            if (leg.State is not (LegState.Ready or LegState.InProgress)) return null;
            var order = (await routing.GetOrderAsync(leg.OrderId, t))!;
            if (order.IsTerminal || order.State == OrderState.ReconciliationRequired) return null;
            if (leg.Sequence == 1 && await maintenance.HoldNewWorkAsync(t)) return null;   // CR-026: the first leg is not sent to the AGV during Maintenance; later legs of a running order are
            if (routeOptions.Value.FifoQueueEnabled && order.QueueSequence is { } position && order.QueueScope is { } scope && leg.PickConfirmedAt is null)
            {   // CR-040 (D-13): inside a scope the legs also leave for the AGV system in queue order
                await routing.LockQueueAsync(scope, t);
                if (await routing.HasOlderUnsentLegInScopeAsync(scope, position, t))
                {
                    if (leg.StateReason != "QUEUE_BEHIND") Event(order, leg, null, "LEG_QUEUED", "An older request of the same queue scope has not been sent yet");
                    leg.TransitionTo(leg.State, "QUEUE_BEHIND", WaitKind.None, clock.UtcNow);
                    return null;
                }
            }

            if (!link.Allowed)
            {   // CR-008A: never dispatch where no real AGV link exists; the leg waits, nothing is lost
                if (leg.State == LegState.InProgress && leg.PickConfirmedAt is null) leg.TransitionTo(LegState.Ready, link.Code, WaitKind.None, clock.UtcNow);
                else leg.TransitionTo(leg.State, link.Code, WaitKind.None, clock.UtcNow);
                return null;
            }

            // CR-092: a Real order of a process fixed to an AMR names that AMR itself: WCS takes no AGV of its own and does not wait for it (the RCS queues)
            var fixedAmr = order.ExecutionMode == WCS.Domain.Rcs.ExecutionMode.Real ? (await plans.EnabledAsync(order.ProcessCode, t))?.AgvCode : null;
            if (dispatchOptions.Value.IsRcsManaged || fixedAmr is not null)
            {   // CR-028: WCS does not choose the AMR - no role lookup, no PER_AGV, no dispatch hold, no AGV1/AGV2. The RCS chooses; the leg carries no robot code and no AgvId.
                //         One leg = one independent RCS task (the contract of ILegDispatcher). Only the PORT check stays: a port with another active Station Transaction is a PLC / Station matter.
                if (leg.State == LegState.Ready)
                {
                    if (await PairCheckAsync(order, leg, t) is not null) return null;   // CR-108
                    if (!await stations.CanOpenAsync(order, leg, leg.SourceLocationCode!, t)
                        || (leg.DestinationLocationCode is { } mdc && !await stations.CanOpenAsync(order, leg, mdc, t)))
                    {
                        if (leg.StateReason != "PORT_BUSY") Event(order, leg, null, "LEG_QUEUED", "A port of the leg has an active Station Transaction");
                        leg.TransitionTo(LegState.Ready, "PORT_BUSY", WaitKind.None, clock.UtcNow);
                        return null;
                    }
                    leg.TransitionTo(LegState.InProgress, fixedAmr is null ? "Sent to the RCS (the RCS chooses the AMR)" : $"Sent to the RCS for AMR {fixedAmr}", WaitKind.None, clock.UtcNow);
                    await stations.OpenForLegAsync(order, leg, leg.SourceLocationCode!, StationOperation.Pickup, t, null, fixedAmr is not null);   // no AMR yet: the transaction is not "AgvAssigned"
                    if (leg.DestinationLocationCode is { } md) await stations.OpenForLegAsync(order, leg, md, StationOperation.Delivery, t, null, fixedAmr is not null);
                    Event(order, leg, null, "LEG_DISPATCHING", fixedAmr is null ? "RCS" : $"agvCode {fixedAmr}");
                }
                return new LegDispatchRequest(leg.Id, leg.AgvRequestCode, null, leg.RackKind, leg.SourceLocationCode!, leg.DestinationLocationCode, order.CreatedAt);
            }

            var agv = await agvs.GetByRoleAsync(RoleOf(leg.RackKind), t);
            if (agv is null || !agv.Enabled) { leg.TransitionTo(leg.State, "AGV_UNAVAILABLE", WaitKind.None, clock.UtcNow); return null; }

            if (leg.AgvId is null)
            {
                await routing.LockAgvAsync(agv.Id, t);   // CR-046 (F1)
                // PER_AGV: busy = a legacy active task, another active leg, or a dispatch hold. The database also refuses two active legs for one AGV.
                var busy = await legacyTasks.GetActiveForAgvAsync(agv.Id, t) is not null
                           || await routing.GetActiveLegForAgvAsync(agv.Id, t) is not null
                           || await agvs.IsOnDispatchHoldAsync(agv.Id, t);
                if (busy)
                {
                    if (leg.StateReason != "AGV_BUSY") Event(order, leg, null, "LEG_QUEUED", "AGV busy (PER_AGV)");
                    leg.TransitionTo(LegState.Ready, "AGV_BUSY", WaitKind.None, clock.UtcNow);
                    return null;
                }
                if (!await stations.CanOpenAsync(order, leg, leg.SourceLocationCode!, t)
                    || (leg.DestinationLocationCode is { } dc && !await stations.CanOpenAsync(order, leg, dc, t)))
                {
                    if (leg.StateReason != "PORT_BUSY") Event(order, leg, null, "LEG_QUEUED", "A port of the leg has an active Station Transaction");
                    leg.TransitionTo(LegState.Ready, "PORT_BUSY", WaitKind.None, clock.UtcNow);
                    return null;
                }
                leg.AssignAgv(agv.Id, clock.UtcNow);
                if (leg.State == LegState.Ready) leg.TransitionTo(LegState.InProgress, "AGV assigned", WaitKind.None, clock.UtcNow);
                await stations.OpenForLegAsync(order, leg, leg.SourceLocationCode!, StationOperation.Pickup, t, agv.Id);
                if (leg.DestinationLocationCode is { } d) await stations.OpenForLegAsync(order, leg, d, StationOperation.Delivery, t, agv.Id);
                Event(order, leg, null, "LEG_DISPATCHING", agv.Code);
            }
            return new LegDispatchRequest(leg.Id, leg.AgvRequestCode, agv.RcsRobotCode, leg.RackKind, leg.SourceLocationCode!, leg.DestinationLocationCode, order.CreatedAt);
        }, ct);
        if (plan is null) return;

        LegDispatchResult result;
        try { result = await dispatcher.DispatchAsync(plan, ct); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Leg dispatch failed for {LegId}", legId);
            result = new LegDispatchResult(LegDispatchOutcome.Unknown, null, ex.Message);
        }

        await uow.ExecuteAsync(async t =>
        {
            var leg = await routing.GetLegAsync(legId, t);
            if (leg is null || leg.IsTerminal) return 0;
            var order = (await routing.GetOrderAsync(leg.OrderId, t))!;
            switch (result.Outcome)
            {
                case LegDispatchOutcome.Accepted when !string.IsNullOrWhiteSpace(result.AgvTaskCode):
                    leg.AttachAgvTask(result.AgvTaskCode!, clock.UtcNow);
                    Event(order, leg, null, "LEG_ACCEPTED", result.AgvTaskCode);
                    break;
                case LegDispatchOutcome.Rejected:
                    // the AGV system created no task: free the AGV and the reservations, fail the leg and the order (never pick another route silently)
                    await ReleaseLegReservationsAsync(leg, t);
                    await stations.CloseForRejectedLegAsync(leg, t);   // CR-050: its untouched ports too, otherwise nothing could ever release them
                    leg.TransitionTo(LegState.Failed, $"AGV_REJECTED: {result.Reason}", WaitKind.None, clock.UtcNow);
                    // CR-164: keep what the AGV system answered, in the order history and in the log (the real adapter does not log it itself)
                    Event(order, leg, null, "LEG_REJECTED", result.Reason is { Length: > 1000 } ? result.Reason[..1000] : result.Reason);
                    logger.LogWarning("The AGV system refused the task of {Source} -> {Destination} (request {RequestCode}): {Reason}. {EventCode}", leg.SourceLocationCode, leg.DestinationLocationCode, leg.AgvRequestCode, result.Reason ?? "-", "RCS_LEG_REFUSED");
                    FailOrder(order, "LEG_REJECTED_BY_AGV_SYSTEM");
                    await EndExchangePartnerAfterRejectionAsync(order, t);   // CR-073
                    break;
                default:
                    // Blocked / Unknown: keep the leg; the next pass retries (the dispatcher is idempotent per request code)
                    // CR-042: recorded when the reason is new or has changed, not on every pass
                    var reason = result.Reason is { Length: > 1000 } ? result.Reason[..1000] : result.Reason;
                    if (await routing.GetLastLegEventAsync(leg.Id, "LEG_DISPATCH_PENDING", t) is not { } last || last.Detail != reason)
                    {
                        Event(order, leg, null, "LEG_DISPATCH_PENDING", reason);
                        if (result.Outcome == LegDispatchOutcome.Unknown)   // CR-164: an unclear answer of the AGV system, once per reason
                            logger.LogWarning("The answer to the task of {Source} -> {Destination} (request {RequestCode}) is unclear: {Reason}. {EventCode}", leg.SourceLocationCode, leg.DestinationLocationCode, leg.AgvRequestCode, reason ?? "-", "RCS_LEG_ANSWER_UNKNOWN");
                    }
                    break;
            }
            return 0;
        }, ct);
    }

    /// <summary>CR-080: with the real RCS the request is committed together with the destination (outbox), so it survives a restart. The Simulator has no RCS session and gets no row.</summary>
    private async Task EnqueueContinuesAsync(List<(string RequestCode, string? TaskCode, string Destination)> continues, CancellationToken ct)
    {
        foreach (var c in continues) await integration.EnqueueContinueAsync(c.RequestCode, c.Destination, ct);
    }

    /// <summary>The first send. What the real RCS answered is kept in the outbox (CR-080); a request that was sent is never sent again by itself.</summary>
    private async Task TryContinueAsync(string requestCode, string? taskCode, string destination, CancellationToken ct)
    {
        try { await dispatcher.ContinueAsync(requestCode, taskCode, destination, ct); }
        catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogWarning(ex, "Continue of leg {Code} failed", requestCode); }
    }

    // ================================================================================ physical events

    public async Task<EventResult> ConfirmPickAsync(Guid legId, ConfirmationSource source, string? user, string? eventKey = null, CancellationToken ct = default)
    {
        using var _frame = DiagnosticContext.Begin(await CorrelationOfLegAsync(legId, ct));   // CR-021
        var continues = new List<(string, string?, string)>();
        var result = await uow.ExecuteAsync(async t =>
        {
            continues.Clear();
            var leg = await routing.GetLegAsync(legId, t);
            if (leg is null) return new EventResult(EventOutcome.Rejected, "Leg not found.", null);
            if (leg.PickConfirmedAt is not null) return new EventResult(EventOutcome.Duplicate, "Pick already confirmed.", null);
            if (leg.State != LegState.InProgress) return new EventResult(EventOutcome.Rejected, $"Pick not valid in leg state {leg.State}.", null);
            var order = (await routing.GetOrderAsync(leg.OrderId, t))!;
            var now = clock.UtcNow;

            var res = (await reservations.ListActiveByTaskAsync(leg.Id, t)).FirstOrDefault(r => r.Kind == ReservationKind.SourceRack);
            var rack = res?.RackId is { } rid ? await racks.GetAsync(rid, t) : null;
            if (rack is null || res is null) return new EventResult(EventOutcome.Rejected, "The leg holds no source rack reservation.", null);
            var src = await locations.GetByCodeAsync(leg.SourceLocationCode!, t);
            var before = rack.Status;
            rack.BeginTransit(leg.Id, now);                  // rack is on the AMR: IN_TRANSIT, no location
            res.Consume(now);
            src?.Touch(now);
            leg.ConfirmPick(now);
            order.BindRack(rack.Id, now);
            inventoryTx.Add(new InventoryTransaction(InventoryEventType.PickConfirmed, rack.Id, src?.Id, null, leg.Id, before, rack.Status, source, user, BindOutcome.NotRequested, $"leg {leg.Sequence} of {order.ProcessCode}", now));
            Event(order, leg, null, "PICK_CONFIRMED", leg.SourceLocationCode, source.ToString());
            await stations.OnHandoverAsync(leg, leg.SourceLocationCode!, t);

            if (leg.DestinationLocationCode is null)
            {   // AfterPick: choose now (still inside the same unit of work)
                var step = order.Snapshot.Step(leg.StepKey)!;
                var behindOlder = await ProgressExistingLegAsync(order, leg, step, continues, t);
                if (!behindOlder && leg.DestinationLocationCode is null && step.WaitBehavior == WaitBehavior.Fail)
                {   // never drop the rack or fail silently while it is on the AMR
                    leg.TransitionTo(LegState.Waiting, "NO_DESTINATION_AND_FAIL_BEHAVIOR", WaitKind.DestinationUnavailable_AgvHoldingRack, now);
                    order.TransitionTo(OrderState.ReconciliationRequired, "RACK_ON_AGV_NO_DESTINATION", WaitKind.None, now);
                    Event(order, leg, null, "RECONCILIATION_REQUIRED", "Rack is on the AMR and no destination exists");
                }
            }
            await EnqueueContinuesAsync(continues, t);
            return new EventResult(EventOutcome.Applied, "Pick confirmed.", null);
        }, ct);
        foreach (var c in continues) await TryContinueAsync(c.Item1, c.Item2, c.Item3, ct);
        if (result.Outcome == EventOutcome.Applied) await notifier.PublishAsync([new WcsEvent("OrderChanged", new { legId })], ct);
        return result with { Order = result.Outcome == EventOutcome.Applied ? await OrderOfLegAsync(legId, ct) : null };
    }

    public async Task<EventResult> ConfirmDropAsync(Guid legId, ConfirmationSource source, string? user, string? externalRackId = null, CancellationToken ct = default)
    {
        using var _frame = DiagnosticContext.Begin(await CorrelationOfLegAsync(legId, ct));   // CR-021
        var continues = new List<(string, string?, string)>();
        var result = await uow.ExecuteAsync(async t =>
        {
            continues.Clear();
            var leg = await routing.GetLegAsync(legId, t);
            if (leg is null) return new EventResult(EventOutcome.Rejected, "Leg not found.", null);
            if (leg.DropConfirmedAt is not null) return new EventResult(EventOutcome.Duplicate, "Drop already confirmed.", null);
            if (leg.PickConfirmedAt is null) return new EventResult(EventOutcome.Rejected, "Drop cannot be confirmed before pick.", null);
            if (leg.DestinationLocationCode is null) return new EventResult(EventOutcome.Rejected, "The leg has no destination.", null);
            if (leg.State is not (LegState.InProgress or LegState.Waiting)) return new EventResult(EventOutcome.Rejected, $"Drop not valid in leg state {leg.State}.", null);
            var order = (await routing.GetOrderAsync(leg.OrderId, t))!;
            var now = clock.UtcNow;

            var rack = await racks.GetAsync(leg.RackId!.Value, t);
            var dest = await locations.GetByCodeAsync(leg.DestinationLocationCode, t);
            if (rack is null || dest is null) return new EventResult(EventOutcome.Rejected, "Rack or destination not found.", null);
            var before = rack.Status;
            // CR-036: a physical drop is recorded as it happened. A model mismatch is NOT a reason to refuse it: the destination is flagged for reconciliation and an event is written.
            var handover = modelGuard.On ? ModelGuard.HandoverViolation(rack, dest, order.Snapshot.ProductModelId) : null;
            rack.PlaceAt(dest.Id, StatusOf(leg.RackKind), now);   // the rack now stands at the destination (a buffer is a real storage location)
            if (placement.OnPlaced(rack, dest, leg.Id, source, user, now) is { } dispositionTx) inventoryTx.Add(dispositionTx);   // CR-036: manual QC station -> ManualHandling (one way)
            if (handover is not null)
            {
                if (modelGuard.Enforcing) dest.SetReconciliationRequired(true, now);
                Event(order, leg, null, handover, $"{modelGuard.Mode}: rack model {rack.ProductModelId?.ToString() ?? "unknown"}, destination {dest.Code} model {dest.ProductModelId?.ToString() ?? "none"}, process model {order.Snapshot.ProductModelId?.ToString() ?? "none"}");
            }
            var bind = BindOutcome.NotRequested;
            if (leg.DestinationNoBind) bind = BindOutcome.NotBoundByProcess;                        // "no bind rack" in the process: never bound here
            else if (!string.IsNullOrWhiteSpace(externalRackId)) { rack.Bind(externalRackId!); bind = BindOutcome.Bound; }
            foreach (var r in await reservations.ListActiveByTaskAsync(leg.Id, t)) r.Consume(now);
            dest.Touch(now);
            leg.ConfirmDrop(now);
            leg.TransitionTo(LegState.Completed, "Rack dropped", WaitKind.None, now);   // the AGV is free from this moment
            inventoryTx.Add(new InventoryTransaction(InventoryEventType.DropConfirmed, rack.Id, null, dest.Id, leg.Id, before, rack.Status, source, user, bind, $"leg {leg.Sequence} of {order.ProcessCode}", now));
            Event(order, leg, null, "DROP_CONFIRMED", leg.DestinationLocationCode, source.ToString());
            await stations.OnHandoverAsync(leg, leg.DestinationLocationCode, t);
            if (RequireReceive && order.ExchangeId is null && order.Snapshot.Step(leg.StepKey)?.DestinationMode == DestinationMode.Candidates)   // CR-121: a one-way order of an exchange group closes the request too
                await ServeReceiveRequestAsync(order, leg, t);   // CR-079
            if (order.State == OrderState.Waiting) order.TransitionTo(OrderState.InProgress, "Drop confirmed", WaitKind.None, now);
            await AdvanceCoreAsync(order, continues, t);   // next step in the same unit of work (completion, waiting at a buffer, next leg)
            await EnqueueContinuesAsync(continues, t);
            return new EventResult(EventOutcome.Applied, "Drop confirmed.", null);
        }, ct);
        foreach (var c in continues) await TryContinueAsync(c.Item1, c.Item2, c.Item3, ct);
        if (result.Outcome == EventOutcome.Applied) { await notifier.PublishAsync([new WcsEvent("OrderChanged", new { legId })], ct); await DispatchPendingAsync(ct); }
        return result with { Order = result.Outcome == EventOutcome.Applied ? await OrderOfLegAsync(legId, ct) : null };
    }

    public async Task ReportLegProblemAsync(Guid legId, string code, string detail, CancellationToken ct = default)
    {
        using var _frame = DiagnosticContext.Begin(await CorrelationOfLegAsync(legId, ct));
        var recorded = await uow.ExecuteAsync(async t =>
        {
            var leg = await routing.GetLegAsync(legId, t);
            if (leg is null || leg.IsTerminal) return false;
            var order = (await routing.GetOrderAsync(leg.OrderId, t))!;
            Event(order, leg, null, code, detail, "RCS");
            if (order.ExchangeId is { } exchange && await routing.GetExchangePartnerAsync(exchange, order.Id, t) is { IsTerminal: false } partner)
                Event(partner, partner.Legs.FirstOrDefault(l => !l.IsTerminal), null, "EXCHANGE_PARTNER_PROBLEM", $"{order.RequestKey}: {code} - {detail}", "RCS");   // CR-073
            return true;
        }, ct);
        if (recorded) await notifier.PublishAsync([new WcsEvent("OrderChanged", new { legId })], ct);
    }

    // ================================================================================ cancel

    public async Task<OrderDto> CancelAsync(Guid orderId, string reason, string? user, CancellationToken ct = default)
    {
        using var _frame = DiagnosticContext.Begin(await CorrelationOfOrderAsync(orderId, ct));   // CR-021
        await uow.ExecuteAsync(async t =>
        {
            var order = await routing.GetOrderAsync(orderId, t) ?? throw AppException.NotFound("ORDER_NOT_FOUND", "Transport Task not found.");
            if (order.IsTerminal) return 0;
            var now = clock.UtcNow;
            // CR-073: the two directions of a running exchange end together, or neither does
            var group = new List<TransportOrder> { order };
            if (order.ExchangeId is { } exchange && await routing.GetExchangePartnerAsync(exchange, order.Id, t) is { IsTerminal: false } partner) group.Add(partner);
            // a rack that is on an AMR (or an AMR in motion) cannot be cancelled blindly: the physical outcome would be unknown
            if (group.Any(o => o.Legs.Any(l => l.RackOnAgv || (l.State == LegState.InProgress && l.AgvTaskCode is not null))))
                throw AppException.Rejected("ORDER_NOT_CANCELLABLE", group.Count == 1 ? "A leg is in motion or the rack is on the AMR; cancel it in the AGV system and reconcile."
                    : "A leg of the exchange is in motion or its rack is on the AMR; neither direction is cancelled. Cancel in the AGV system and reconcile.");
            foreach (var o in group)
            {
                foreach (var leg in o.Legs.Where(l => !l.IsTerminal))
                {
                    await ReleaseLegReservationsAsync(leg, t);
                    leg.TransitionTo(LegState.Cancelled, reason, WaitKind.None, now);
                    await stations.FailForLegAsync(leg.Id, "ORDER_CANCELLED", t);
                }
                o.TransitionTo(OrderState.Cancelled, reason, WaitKind.None, now);
                Event(o, null, null, "ORDER_CANCELLED", o == order ? $"{reason} by {user}" : $"{reason} by {user} (with {order.RequestKey}, same exchange)");
            }
            return 0;
        }, ct);
        await notifier.PublishAsync([new WcsEvent("OrderChanged", new { orderId })], ct);
        return await GetDtoAsync(orderId, ct);
    }

    public async Task AbortPlannedAsync(Guid orderId, bool cancel, string reason, string actor, CancellationToken ct = default)
    {
        using var _frame = DiagnosticContext.Begin(await CorrelationOfOrderAsync(orderId, ct));
        await uow.ExecuteAsync(async t =>
        {
            if (await routing.GetOrderAsync(orderId, t) is not { IsTerminal: false } order || order.State == OrderState.ReconciliationRequired) return 0;
            var now = clock.UtcNow;
            if (!cancel)
            {   // the AMR may hold or have put down the rack: a person checks where it is
                order.TransitionTo(OrderState.ReconciliationRequired, reason, WaitKind.None, now);
                Event(order, null, null, "RECONCILIATION_REQUIRED", $"{reason} ({actor})");
                return 0;
            }
            await CancelPlannedCoreAsync(order, reason, actor, t);
            return 0;
        }, ct);
        await notifier.PublishAsync([new WcsEvent("OrderChanged", new { orderId })], ct);
    }

    public async Task EndAfterRcsCancelAsync(IReadOnlyList<Guid> orderIds, bool cancel, string reason, string actor, CancellationToken ct = default)
    {
        if (orderIds.Count == 0) return;
        using var _frame = DiagnosticContext.Begin(await CorrelationOfOrderAsync(orderIds[0], ct));
        await uow.ExecuteAsync(async t =>
        {
            foreach (var id in orderIds)
            {
                if (await routing.GetOrderAsync(id, t) is not { IsTerminal: false } order) continue;
                if (cancel) { await CancelPlannedCoreAsync(order, reason, actor, t); continue; }
                if (order.State == OrderState.ReconciliationRequired) continue;
                order.TransitionTo(OrderState.ReconciliationRequired, reason, WaitKind.None, clock.UtcNow);   // the AMR may hold or have put down the rack: a person checks where it is
                Event(order, null, null, "RECONCILIATION_REQUIRED", $"{reason} ({actor})");
            }
            return 0;
        }, ct);
        await notifier.PublishAsync([.. orderIds.Select(id => new WcsEvent("OrderChanged", new { orderId = id }))], ct);
    }

    private async Task CancelPlannedCoreAsync(TransportOrder order, string reason, string actor, CancellationToken t)
    {
        var now = clock.UtcNow;
        foreach (var leg in order.Legs.Where(l => !l.IsTerminal))
        {
            await ReleaseLegReservationsAsync(leg, t);
            leg.TransitionTo(LegState.Cancelled, reason, WaitKind.None, now);
            await stations.FailForLegAsync(leg.Id, "ORDER_CANCELLED", t);
        }
        order.TransitionTo(OrderState.Cancelled, reason, WaitKind.None, now);
        Event(order, null, null, "ORDER_CANCELLED", $"{reason} by {actor}");
    }

    /// <summary>CR-108: the orders the rule applies to - a physical PLC request, a process whose plan uses the physical PLC, no rack exchange (CR-073 untouched).</summary>
    private async Task<RcsPlanDefinition?> PairRuleAsync(TransportOrder order, CancellationToken t, bool allowExchange = false)
    {
        if (!routeOptions.Value.CancelWaitingOnWithdraw || order.ExecutionMode != WCS.Domain.Rcs.ExecutionMode.Real || (order.ExchangeGroup is not null && !allowExchange)
            || !order.RequestKey.StartsWith(PlcSignalHandshake.RealRequestKeyPrefix, StringComparison.Ordinal)) return null;
        return await plans.EnabledAsync(order.ProcessCode, t) is { } plan && plan.RealPlc != RealPlcModes.Off ? plan : null;
    }

    /// <summary>
    /// CR-108: right before a task is sent to the RCS. The station the rack is taken from must still ask (1): otherwise the order is cancelled (nothing was sent). A PLC station the rack is
    /// brought to must still ask (2): otherwise the leg waits until it asks again. A value WCS never read is not checked. NULL = send.
    /// </summary>
    private async Task<string?> PairCheckAsync(TransportOrder order, TransportLeg leg, CancellationToken t)
    {
        if (await PairRuleAsync(order, t) is not { } plan) return null;
        var now = clock.UtcNow;
        if (string.Equals(leg.SourceLocationCode, order.RequestLocationCode, StringComparison.OrdinalIgnoreCase)
            && await plans.RequestValueAtAsync(order.RequestLocationCode, t) is { } source && source != 1)
        {
            await CancelPlannedCoreAsync(order, $"REQUEST_WITHDRAWN: PLC_MissionRequest of {order.RequestLocationCode} = {source} before the task was sent", Wcs, t);
            logger.LogWarning("Order {RequestKey} cancelled before dispatch: {Station} no longer asks. {EventCode}", order.RequestKey, order.RequestLocationCode, "REQUEST_WITHDRAWN");
            return "cancelled";
        }
        if (RequireReceive && !plan.SkipReceiveRequest && leg.DestinationLocationCode is { } dest && order.Snapshot.Step(leg.StepKey)?.DestinationMode == DestinationMode.Candidates
            && await plans.RequestValueAtAsync(dest, t) is { } drop && drop != 2)
        {
            if (leg.StateReason != "PAIR_NOT_REQUESTING") Event(order, leg, null, "LEG_HELD_PAIR", $"{dest}: PLC_MissionRequest = {drop}, 2 expected; the task is sent when it asks again");
            leg.TransitionTo(LegState.Ready, "PAIR_NOT_REQUESTING", WaitKind.None, now);
            return "held";
        }
        return null;
    }

    /// <summary>
    /// CR-108: the station that created a waiting order no longer asks (its PLC_MissionRequest is not 1 any more). The order is cancelled while nothing was sent to the RCS; once a task exists the
    /// step rules of CR-107 apply. Returns true when the order was cancelled.
    /// </summary>
    /// <summary>CR-140: an order of a rack exchange (CR-073) may be withdrawn only while it waits for a partner and has no leg; once the pair started both legs exist and the CR-073 rules decide.</summary>
    public static bool MayWithdrawWhileWaiting(TransportOrder order) => order.ExchangeGroup is null || order.Legs.Count == 0;

    public async Task<bool> WithdrawRequestAsync(Guid orderId, string station, int value, CancellationToken ct = default)
    {
        var cancelled = await uow.ExecuteAsync(async t =>
        {
            if (await routing.GetOrderAsync(orderId, t) is not { IsTerminal: false } order || order.State == OrderState.ReconciliationRequired) return false;
            if (PlcSignalHandshake.KindOf(order.RequestKey) == value) return false;   // CR-133: the station still asks for what this order was made for (a delivery order of a station that still says 2)
            if (await PairRuleAsync(order, t, allowExchange: true) is null) return false;   // CR-140: an exchange order is withdrawn too, but only while it has no leg (see below)
            if (!MayWithdrawWhileWaiting(order)) return false;   // CR-140: a started exchange (both legs exist) is never withdrawn one direction alone
            if (order.Legs.Any(l => l.AgvTaskCode is not null || l.State == LegState.InProgress || l.IsTerminal)) return false;   // sent, being sent, or done: not a waiting order
            await CancelPlannedCoreAsync(order, $"REQUEST_WITHDRAWN: PLC_MissionRequest of {station} = {value} while the order waited", "PLC", t);
            return true;
        }, ct);
        if (cancelled)
        {
            logger.LogWarning("Waiting order of {Station} cancelled: the station no longer asks. {EventCode}", station, "REQUEST_WITHDRAWN");
            await notifier.PublishAsync([new WcsEvent("OrderChanged", new { orderId })], ct);
        }
        return cancelled;
    }

    /// <summary>The ways an Admin may close an order under reconciliation (CR-144, approved by the project owner 2026-12-07).</summary>
    public static readonly string[] CloseOutcomes = ["Cancel", "Fail", "Complete"];

    /// <summary>
    /// CR-144: the order is in <see cref="OrderState.ReconciliationRequired"/> (for example the cancel of a leg that was inside a station could not be confirmed by the RCS) and an Admin has checked the site and the RCS.
    /// Cancel: legs cancelled, order Cancelled. Fail: open legs Failed, order Failed (a picked rack stays held until "release racks"). Complete: a leg that was running is Completed, the others (never run) Cancelled, order Completed.
    /// In every case the reservations of the legs are released, the station transactions of the legs fail (their ports are free again) and the AMR is no longer held. NO rack is moved and NO stock is changed: that is done on the Inventory screen with a reason.
    /// </summary>
    public async Task<OrderDto> CloseReconciliationAsync(Guid orderId, string outcome, string reason, bool confirmed, string? user, CancellationToken ct = default)
    {
        var why = reason?.Trim();
        if (string.IsNullOrEmpty(why)) throw AppException.Validation("REASON_REQUIRED", "A reason is required.");
        var kind = CloseOutcomes.FirstOrDefault(o => string.Equals(o, outcome, StringComparison.OrdinalIgnoreCase)) ?? throw AppException.Validation("OUTCOME_INVALID", "Outcome must be Cancel, Fail or Complete.");
        if (!confirmed) throw AppException.Validation("CONFIRMATION_REQUIRED", "Confirm that the site and the RCS were checked.");
        var actor = user ?? "admin";
        using var _frame = DiagnosticContext.Begin(await CorrelationOfOrderAsync(orderId, ct));
        await uow.ExecuteAsync(async t =>
        {
            var order = await routing.GetOrderAsync(orderId, t) ?? throw AppException.NotFound("ORDER_NOT_FOUND", "Transport Task not found.");
            if (order.State != OrderState.ReconciliationRequired) throw AppException.Rejected("ORDER_NOT_IN_RECONCILIATION", "Only an order that waits for reconciliation can be closed here.");
            var now = clock.UtcNow;
            var text = $"RECONCILIATION_CLOSED ({kind}) by {actor}: {why}";
            foreach (var leg in order.Legs.Where(l => !l.IsTerminal))
            {
                await ReleaseLegReservationsAsync(leg, t);
                await stations.FailForLegAsync(leg.Id, "RECONCILIATION_CLOSED", t);
                var next = kind switch { "Cancel" => LegState.Cancelled, "Fail" => LegState.Failed, _ => leg.State == LegState.InProgress ? LegState.Completed : LegState.Cancelled };
                leg.TransitionTo(next, text, WaitKind.None, now);
            }
            switch (kind)
            {
                case "Cancel": order.TransitionTo(OrderState.Cancelled, text, WaitKind.None, now); break;
                case "Fail": order.TransitionTo(OrderState.Failed, text, WaitKind.None, now); break;
                default: order.TransitionTo(OrderState.InProgress, text, WaitKind.None, now); order.TransitionTo(OrderState.Completed, text, WaitKind.None, now); break;
            }
            Event(order, null, null, "RECONCILE_ORDER_CLOSED", (text.Length > 900 ? text[..900] : text), "Admin " + actor);
            return 0;
        }, ct);
        logger.LogWarning("Order {OrderId} under reconciliation closed as {Outcome} by {User}: {Reason}. {EventCode}", orderId, kind, actor, why, "RECONCILE_ORDER_CLOSED");
        await notifier.PublishAsync([new WcsEvent("OrderChanged", new { orderId })], ct);
        return await GetDtoAsync(orderId, ct);
    }

    public async Task<OrderDto> ReleaseRacksAsync(Guid orderId, string reason, string? user, CancellationToken ct = default)
    {
        var why = reason?.Trim();
        if (string.IsNullOrEmpty(why)) throw AppException.Validation("REASON_REQUIRED", "A reason is required.");
        using var _frame = DiagnosticContext.Begin(await CorrelationOfOrderAsync(orderId, ct));
        await uow.ExecuteAsync(async t =>
        {
            var order = await routing.GetOrderAsync(orderId, t) ?? throw AppException.NotFound("ORDER_NOT_FOUND", "Transport Task not found.");
            if (!order.RacksHeld) throw AppException.Rejected("ORDER_HOLDS_NO_RACK", "This order holds no rack that needs a release.");
            var ids = order.Legs.Where(l => l.PickConfirmedAt is not null && l.RackId is not null).Select(l => l.RackId!.Value).Distinct().ToList();
            foreach (var id in ids)   // a rack without a confirmed position is not released: its position has to be resolved first
                if (await racks.GetAsync(id, t) is { } rack && (rack.CurrentLocationId is null || rack.Status is RackStatus.InTransit or RackStatus.Unknown))
                    throw AppException.Conflict("RACK_POSITION_NOT_CONFIRMED", $"Rack {rack.ExternalRackId ?? id.ToString()} has no confirmed position: reconcile it first. Nothing was released.");
            order.ReleaseHeldRacks(clock.UtcNow);
            Event(order, null, null, "ORDER_RACKS_RELEASED", $"{why} by {user}; racks: {string.Join(", ", ids)}");
            return 0;
        }, ct);
        await notifier.PublishAsync([new WcsEvent("OrderChanged", new { orderId })], ct);
        return await GetDtoAsync(orderId, ct);
    }

    private async Task ReleaseLegReservationsAsync(TransportLeg leg, CancellationToken ct)
    {
        foreach (var r in await reservations.ListActiveByTaskAsync(leg.Id, ct)) r.Release(clock.UtcNow);
    }

    // ================================================================================ read helpers

    private Task<OrderDto> GetDtoAsync(Guid id, CancellationToken ct) => uow.ExecuteAsync(async t =>
    {
        var o = await routing.GetOrderAsync(id, t) ?? throw AppException.NotFound("ORDER_NOT_FOUND", "Transport Task not found.");
        return o.ToDto(await routing.ListTransactionsAsync(false, null, id, 50, t));
    }, ct);

    private Task<OrderDto?> OrderOfLegAsync(Guid legId, CancellationToken ct) => uow.ExecuteAsync(async t =>
    {
        var leg = await routing.GetLegAsync(legId, t);
        if (leg is null) return null;
        var o = await routing.GetOrderAsync(leg.OrderId, t);
        return o?.ToDto(await routing.ListTransactionsAsync(false, null, o.Id, 50, t));
    }, ct);
}
