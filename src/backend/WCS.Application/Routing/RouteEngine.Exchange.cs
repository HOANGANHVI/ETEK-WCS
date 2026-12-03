using WCS.Application.Abstractions;
using WCS.Domain.Common;
using WCS.Domain.Inventory;
using WCS.Domain.Routing;

namespace WCS.Application.Routing;

/// <summary>
/// CR-073: the Exchange Group. Two orders of the same exchange group - one taking a full rack from station X to station Y, one taking an empty rack from Y to X - are started together or not at all,
/// without any buffer:
/// 1. start (one transaction): both racks, both destinations, both ports and two AGVs are checked and reserved; one exchange runs at a time;
/// 2. both AMRs pick; no leg has a destination yet, so no AMR is sent to a station that still holds a rack;
/// 3. a destination is given to a leg only after the partner has picked its rack there and left the port.
/// When a pick fails the other AMR keeps its rack and waits for an Admin (project owner decision); nothing is moved, released or marked completed automatically.
/// </summary>
public sealed partial class RouteEngine
{
    private const string ExchangeLock = "exchange";
    private static readonly TimeSpan FleetAnswerAge = TimeSpan.FromSeconds(60);

    private LegCreation ExchangeWait(TransportOrder order, StepSnapshot step, string detail)
    {
        if (detail.Length > 800) detail = detail[..800];
        if (order.State != OrderState.Waiting || order.WaitKind != WaitKind.ExchangeNotReady || order.StateReason != detail) Event(order, null, null, "ORDER_WAITING", $"{step.StepKey}: {detail}");
        order.TransitionTo(OrderState.Waiting, detail, WaitKind.ExchangeNotReady, clock.UtcNow);
        return LegCreation.Waiting;
    }

    /// <summary>
    /// CR-073: starts the exchange with a partner order. CR-121 (project owner 2026-12-03): when no exchange starts and a destination station asks to receive a rack (PLC_MissionRequest = 2, or its
    /// delivery order that has not started), NULL is returned: the order runs one way like every other order (destination chosen and reserved before the pick). The exchange is preferred.
    /// </summary>
    private async Task<LegCreation?> StartExchangeAsync(TransportOrder order, StepSnapshot step, CancellationToken ct)
    {
        await routing.LockQueueAsync(ExchangeLock, ct);   // one exchange decision at a time, until the transaction ends
        if (await routing.HasOpenExchangeAsync(ct))
            return await OneWayAsync(order, step, ct) ? null : ExchangeWait(order, step, "EXCHANGE_BUSY: another exchange is not finished; one exchange runs at a time.");

        var why = $"EXCHANGE_NO_PARTNER: {order.RequestLocationCode} waits for the opposite rack request of exchange {order.ExchangeGroup} at {string.Join(" or ", step.Destinations.Select(c => c.LocationCode))}; one direction never runs alone.";
        foreach (var id in await routing.ListUnpairedExchangeOrderIdsAsync(order.ExchangeGroup!, ct))
        {
            if (id == order.Id || await routing.GetOrderAsync(id, ct) is not { } partner || partner.RackKind == order.RackKind) continue;
            if (partner.Snapshot.Step(partner.CurrentStepKey) is not { IsMovement: true } theirStep) continue;
            // the two requests swap racks: each destination is the other request's station
            if (!step.Destinations.Any(c => Same(c.LocationCode, partner.RequestLocationCode)) || !theirStep.Destinations.Any(c => Same(c.LocationCode, order.RequestLocationCode))) continue;
            if (partner.State == OrderState.Created) partner.TransitionTo(OrderState.Accepted, "Accepted", WaitKind.None, clock.UtcNow);
            if (partner.QueueSequence is not null && !await QueueReadinessAsync(partner, ct)) { why = $"EXCHANGE_PARTNER_NOT_READY: {partner.RequestKey}: {partner.StateReason}"; continue; }
            var blocker = await TryStartPairAsync(order, step, partner, theirStep, ct);
            if (blocker is null) return LegCreation.Created;
            why = $"EXCHANGE_NOT_READY with {partner.RequestKey}: {blocker}";
        }
        return await OneWayAsync(order, step, ct) ? null : ExchangeWait(order, step, why);
    }

    /// <summary>CR-121: a destination of the step asks to receive a rack. Only with the receive rule on (without it no station's request is known).</summary>
    private async Task<bool> OneWayAsync(TransportOrder order, StepSnapshot step, CancellationToken ct)
    {
        if (!RequireReceive) return false;
        foreach (var c in step.Destinations)
            if (await AskedToReceiveAsync(c.LocationCode, order.RackKind, ct)) return true;
        return false;
    }

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// <summary>NULL = both directions were started. Otherwise the reason why neither was: nothing has been created or reserved.</summary>
    private async Task<string?> TryStartPairAsync(TransportOrder first, StepSnapshot firstStep, TransportOrder second, StepSnapshot secondStep, CancellationToken ct)
    {
        var pair = new[] { (Order: first, Step: firstStep, Other: second), (Order: second, Step: secondStep, Other: first) };
        var racksToMove = new Dictionary<Guid, Rack>();
        foreach (var (o, _, other) in pair)
        {
            if (await QueueBlockAsync(o, ct, other.Id) is { } queued) return queued.Detail;
            var mc = new ModelContext(o.Snapshot.ProductModelId);
            var source = o.RequestLocationCode;
            if (!await eval.SourceUsableAsync(source, o.RackKind, [], o.Id, ct, mc)) return $"{source}: {await eval.SourceBlockerAsync(source, o.RackKind, o.Id, ct, mc)}";
            var location = (await locations.GetByCodeAsync(source, ct))!;
            var rack = await racks.FindForOrderAsync(o.Id, location.Id, StatusOf(o.RackKind), modelGuard.SelectionFor(mc.ProcessModelId), ct);
            if (rack is null) return $"No unreserved {o.RackKind} rack at {source}";
            racksToMove[o.Id] = rack;
        }
        foreach (var (o, _, other) in pair)
            if (await eval.ExchangeDestinationBlockerAsync(other.RequestLocationCode, o.RackKind, 1, 0, [o.Id, other.Id], ct, new ModelContext(o.Snapshot.ProductModelId)) is { } blocked) return blocked;
        if (guard.Check() is { Allowed: false } link) return $"the AGV system cannot be reached ({link.Code})";

        // two AGVs, both free now
        var assigned = new Dictionary<Guid, Domain.Agvs.Agv>();
        if (dispatchOptions.Value.IsRcsManaged)
        {
            var idle = await robotMapper.CountIdleAsync(clock.UtcNow - FleetAnswerAge, ct);
            if (idle < 2) return $"two idle AMRs are needed; the fleet reports {idle}";
            var most = dispatchOptions.Value.MaxInFlightTasks;
            if (most > 0 && await routing.CountInFlightLegsByModeAsync(true, ct) + 2 > most) return $"two tasks would exceed the limit of {most} tasks in flight";
        }
        else
        {
            foreach (var (o, _, _) in pair)
            {
                var agv = await agvs.GetByRoleAsync(RoleOf(o.RackKind), ct);
                if (agv is null || !agv.Enabled) return $"the AGV for {o.RackKind} racks is not available";
                if (assigned.Values.Any(a => a.Id == agv.Id)) return "two different AGVs are needed";
                assigned[o.Id] = agv;
            }
            foreach (var agv in assigned.Values.OrderBy(a => a.Id))
            {
                await routing.LockAgvAsync(agv.Id, ct);
                if (await legacyTasks.GetActiveForAgvAsync(agv.Id, ct) is not null || await routing.GetActiveLegForAgvAsync(agv.Id, ct) is not null || await agvs.IsOnDispatchHoldAsync(agv.Id, ct))
                    return $"two free AGVs are needed; {agv.Code} is busy or on hold";
            }
        }

        // everything holds: both directions are created, reserved and given an AGV together
        var now = clock.UtcNow;
        var exchangeId = Guid.NewGuid();
        foreach (var (o, s, other) in pair)
        {
            o.JoinExchange(exchangeId, now);
            var rack = racksToMove[o.Id];
            var source = (await locations.GetByCodeAsync(o.RequestLocationCode, ct))!;
            var target = (await locations.GetByCodeAsync(other.RequestLocationCode, ct))!;
            var noBind = s.Destinations.First(c => Same(c.LocationCode, other.RequestLocationCode)).NoBind;
            var leg = TransportLeg.Create(o.Id, o.NextLegSequence(), s.StepKey, s.Type, o.RequestLocationCode, null, o.RackKind, noBind, now);
            leg.BindRack(rack.Id, now);
            routing.Add(leg);
            o.Legs.Add(leg);
            reservations.Add(Reservation.ForSourceRack(leg.Id, rack.Id, source.Id, now));
            reservations.Add(Reservation.ForDestination(leg.Id, target.Id, now));   // the slot the partner leaves is kept for this leg
            source.Touch(now);
            target.Touch(now);
            leg.TransitionTo(LegState.Ready, "Leg ready for dispatch", WaitKind.None, now);
            o.TransitionTo(OrderState.InProgress, $"Leg {leg.Sequence} created", WaitKind.None, now);
            Event(o, leg, null, "EXCHANGE_STARTED", $"with {other.RequestKey}: {o.RequestLocationCode} -> {other.RequestLocationCode} after both racks are picked");
            if (assigned.TryGetValue(o.Id, out var agv))
            {
                leg.AssignAgv(agv.Id, now);
                leg.TransitionTo(LegState.InProgress, "AGV assigned", WaitKind.None, now);
                await stations.OpenForLegAsync(o, leg, o.RequestLocationCode, StationOperation.Pickup, ct, agv.Id);
                Event(o, leg, null, "LEG_DISPATCHING", agv.Code);
            }
            else
            {
                leg.TransitionTo(LegState.InProgress, "Sent to the RCS (the RCS chooses the AMR)", WaitKind.None, now);
                await stations.OpenForLegAsync(o, leg, o.RequestLocationCode, StationOperation.Pickup, ct, null, false);
                Event(o, leg, null, "LEG_DISPATCHING", "RCS");
            }
        }
        return null;
    }

    /// <summary>The destination of an exchange leg is the station the partner picks at; it is given only when that station is really free.</summary>
    private async Task AssignExchangeDestinationAsync(TransportOrder order, TransportLeg leg, StepSnapshot step, List<(string, string?, string)> continues, CancellationToken ct)
    {
        var partner = await routing.GetExchangePartnerAsync(order.ExchangeId!.Value, order.Id, ct);
        if (partner is null) { HoldWithRack(order, leg, step, blocked: "EXCHANGE_PARTNER_MISSING: the other order of the exchange does not exist; AMR holds the rack"); return; }
        var target = partner.RequestLocationCode;
        var theirs = partner.Legs.OrderByDescending(l => l.Sequence).FirstOrDefault();
        if (!partner.IsTerminal && theirs?.PickConfirmedAt is null)
        {
            var problem = theirs is null ? null : await routing.GetLastLegEventAsync(theirs.Id, "LEG_RCS_INTERRUPTED", ct);
            HoldWithRack(order, leg, step, blocked: problem is null
                ? $"EXCHANGE_WAIT_PARTNER: AMR holds the rack until the rack of {target} has been picked"
                : $"EXCHANGE_PARTNER_PROBLEM: AMR holds the rack; the pick at {target} failed ({problem.Detail}). An Admin has to resolve it.");
            return;
        }
        var location = await locations.GetByCodeAsync(target, ct);
        var own = (await reservations.ListActiveByTaskAsync(leg.Id, ct)).Count(r => r.Kind == ReservationKind.DestinationLocation && r.LocationId == location?.Id);
        var candidate = step.Destinations.FirstOrDefault(c => Same(c.LocationCode, target));
        var blocker = await eval.ExchangeDestinationBlockerAsync(target, leg.RackKind, 0, own, [order.Id], ct, new ModelContext(order.Snapshot.ProductModelId));
        if (blocker is null && (candidate is null || !await eval.AllAsync(candidate.Conditions, target, leg.RackKind, ct, null, order.Id))) blocker = $"a configured condition excludes {target}";
        if (blocker is not null)
        {
            var ended = partner.IsTerminal && theirs?.PickConfirmedAt is null ? $" The other order ({partner.RequestKey}) ended without picking its rack: an Admin has to resolve it." : "";
            HoldWithRack(order, leg, step, blocked: $"EXCHANGE_WAIT_DESTINATION: AMR holds the rack; {blocker}.{ended}");
            return;
        }
        leg.SetDestination(target, candidate!.NoBind, clock.UtcNow);
        if (own == 0) await ReserveDestinationAsync(leg, target, ct);
        await stations.OpenForLegAsync(order, leg, target, StationOperation.Delivery, ct);
        if (leg.State == LegState.Waiting) leg.TransitionTo(LegState.InProgress, "Destination assigned", WaitKind.None, clock.UtcNow);
        if (order.State == OrderState.Waiting) order.TransitionTo(OrderState.InProgress, "Destination assigned", WaitKind.None, clock.UtcNow);
        Event(order, leg, null, "DESTINATION_ASSIGNED", target);
        continues.Add((leg.AgvRequestCode, leg.AgvTaskCode, target));
    }

    /// <summary>The AGV system refused one direction. A partner that was not sent yet is cancelled with it; a partner already on its way keeps its rack once picked and waits for an Admin.</summary>
    private async Task EndExchangePartnerAfterRejectionAsync(TransportOrder order, CancellationToken ct)
    {
        if (order.ExchangeId is not { } id || await routing.GetExchangePartnerAsync(id, order.Id, ct) is not { IsTerminal: false } partner) return;
        var open = partner.Legs.FirstOrDefault(l => !l.IsTerminal);
        if (open is not null && open.AgvTaskCode is null && open.PickConfirmedAt is null)
        {
            await ReleaseLegReservationsAsync(open, ct);
            await stations.CloseForRejectedLegAsync(open, ct);
            open.TransitionTo(LegState.Cancelled, "EXCHANGE_PARTNER_REJECTED", WaitKind.None, clock.UtcNow);
            partner.TransitionTo(OrderState.Cancelled, "EXCHANGE_PARTNER_REJECTED", WaitKind.None, clock.UtcNow);
            Event(partner, open, null, "ORDER_CANCELLED", $"EXCHANGE_PARTNER_REJECTED: the AGV system refused {order.RequestKey}; this direction had not been sent");
        }
        else Event(partner, open, null, "EXCHANGE_PARTNER_FAILED", $"the AGV system refused {order.RequestKey}; this direction was already sent. An Admin has to resolve it.");
    }
}
