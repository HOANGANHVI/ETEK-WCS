using WCS.Domain.Common;
using WCS.Domain.Routing;

namespace WCS.Application.Routing;

/// <summary>
/// CR-079: stock never means "this station wants a rack". An order that chooses among candidates may use a PLC station only while the station asks to receive one:
/// its delivery order that has not started, or a recorded receive request. Locations without PLC (buffers, manual QC) are used by free capacity as before.
/// One request takes one rack: the destination reservation keeps a second order out, and the drop closes the request.
/// </summary>
public sealed partial class RouteEngine
{
    private bool RequireReceive => routeOptions.Value.RequireReceiveRequest;

    /// <summary>CR-083: the RCS plan of a process may say that its destination only has to be free.</summary>
    private async Task<bool> SkipsReceiveAsync(TransportOrder order, CancellationToken ct) => await plans.EnabledAsync(order.ProcessCode, ct) is { SkipReceiveRequest: true };

    private async Task<bool> IsPlcStationAsync(string code, CancellationToken ct) =>
        await routing.FindPortByLocationAsync(code, ct) is not null || await locations.GetByCodeAsync(code, ct) is { RequiresPlcPermission: true };

    private async Task<bool> ReceiveAllowedAsync(string code, RackKind kind, CancellationToken ct) =>
        !await IsPlcStationAsync(code, ct)
        || await routing.FindWaitingDeliveryOrderAsync(code, kind, ct) is not null
        || await routing.FindOpenReceiveRequestAsync(code, ct) is not null;

    /// <summary>CR-121: the station itself asks to receive a rack: its delivery order that has not started, or a recorded receive request. Free capacity alone is not asking.</summary>
    private async Task<bool> AskedToReceiveAsync(string code, RackKind kind, CancellationToken ct) =>
        await routing.FindWaitingDeliveryOrderAsync(code, kind, ct) is not null || await routing.FindOpenReceiveRequestAsync(code, ct) is not null;

    /// <summary>A waiting order that can take a rack now and may put it down at the station of this delivery order.</summary>
    private async Task<TransportOrder?> OrderBringingToAsync(TransportOrder delivery, CancellationToken ct)
    {
        var target = delivery.RequestLocationCode;
        if (!await IsPlcStationAsync(target, ct)) return null;
        foreach (var other in await routing.ListUnstartedOrdersAsync(delivery.RackKind, ct))
        {
            if (other.Id == delivery.Id || other.QueueHeld || other.WaitKind is WaitKind.QueueBehind or WaitKind.QueueScopeUndetermined) continue;
            if (other.Snapshot.Step(other.CurrentStepKey) is not { IsMovement: true, SourceMode: SourceMode.Request, DestinationMode: DestinationMode.Candidates } step) continue;
            if (!step.Destinations.Any(c => string.Equals(c.LocationCode, target, StringComparison.OrdinalIgnoreCase))) continue;
            if (await eval.SourceUsableAsync(other.RequestLocationCode, other.RackKind, [], other.Id, ct, new ModelContext(other.Snapshot.ProductModelId, other.ExecutionMode == WCS.Domain.Rcs.ExecutionMode.Real))) return other;
        }
        return null;
    }

    private async Task ServeReceiveRequestAsync(TransportOrder order, TransportLeg leg, CancellationToken ct)
    {
        var code = leg.DestinationLocationCode!;
        if (!await IsPlcStationAsync(code, ct)) return;
        var now = clock.UtcNow;
        if (await routing.FindWaitingDeliveryOrderAsync(code, leg.RackKind, ct) is { } waiting && waiting.Id != order.Id)
        {   // the station got its rack: its own request must not fetch a second one
            var why = $"SERVED_BY_OTHER_ORDER: {order.RequestKey} ({order.ProcessCode}) delivered the rack to {code}";
            if (waiting.State == OrderState.Created) waiting.TransitionTo(OrderState.Accepted, "Accepted", WaitKind.None, now);
            if (waiting.State == OrderState.Accepted) waiting.TransitionTo(OrderState.Waiting, why, WaitKind.DestinationUnavailable, now);
            waiting.TransitionTo(OrderState.Redirected, why, WaitKind.None, now);   // CR-133: not "Completed" (nothing was fetched for it) and not "Cancelled"
            Event(waiting, null, null, "RECEIVE_SERVED", why);
            Event(order, leg, null, "RECEIVE_REQUEST_SERVED", $"{code}: {waiting.RequestKey}");
        }
        else if (await routing.FindOpenReceiveRequestAsync(code, ct) is { } request)
        {
            request.Fulfil(order.Id, now);
            Event(order, leg, null, "RECEIVE_REQUEST_SERVED", $"{code}: request of {request.Source}");
        }
    }
}
