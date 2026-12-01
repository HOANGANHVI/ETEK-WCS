using WCS.Application.Abstractions;
using WCS.Domain.Common;
using WCS.Domain.Inventory;
using WCS.Domain.Locations;
using WCS.Domain.Routing;

namespace WCS.Application.Routing;

/// <summary>
/// Evaluates the controlled condition types against WCS inventory and the PLC link state. It never executes configuration text: a condition is a
/// <see cref="ConditionType"/> plus a parameter, and an unknown parameter makes the condition FALSE (never "unknown means true").
/// </summary>
public sealed class RouteConditionEvaluator(ILocationRepository locations, IRackRepository racks, IReservationRepository reservations,
    IRoutingRepository routing, IPlcLinkStatus link, ModelGuard modelGuard)
{
    private static RackStatus StatusOf(RackKind k) => k == RackKind.Full ? RackStatus.Full : RackStatus.Empty;

    /// <summary>Conditions that read the recorded stock of a location.</summary>
    public static bool IsStock(ConditionType t) => t is ConditionType.LocationAvailable or ConditionType.CapacityAvailable or ConditionType.RackPresent or ConditionType.RackTypeMatch
        or ConditionType.InventoryState or ConditionType.RackBinding;

    private static bool StoresRacks(LocationType t) => t is not (LocationType.WaitingPosition or LocationType.Waypoint);

    /// <summary>True for a location type that can hold a stored rack (an intermediate waiting position never does).</summary>
    public static bool CanStoreRack(LocationType t) => StoresRacks(t);

    /// <param name="orderId">CR-042 (OQ-42-08): the order that asks. Racks it owns count for it; racks owned by another order are never "present" for anyone else.</param>
    public async Task<bool> EvaluateAsync(ConditionSpec c, string defaultLocationCode, RackKind kind, CancellationToken ct = default, RackSelection? selection = null, Guid? orderId = null)
    {
        var code = string.IsNullOrWhiteSpace(c.LocationCode) ? defaultLocationCode : c.LocationCode!;
        var loc = await locations.GetByCodeAsync(code, ct);
        if (loc is null) return false;
        switch (c.Type)
        {
            case ConditionType.LocationEnabled:
                return loc.Enabled;
            case ConditionType.LocationAvailable:
            case ConditionType.CapacityAvailable:
            {
                if (c.Type == ConditionType.LocationAvailable && !loc.Accepts(kind)) return false;
                var (occ, res) = await CountsAsync(loc, ct);
                return StoresRacks(loc.Type) && loc.HasFreeSlot(occ, res);
            }
            case ConditionType.RackPresent:
                return loc.Enabled && !loc.ReconciliationRequired && await FindRackAsync(loc.Id, kind, selection, orderId, ct) is not null;
            case ConditionType.RackTypeMatch:
            {
                var rack = await FindRackAsync(loc.Id, kind, selection, orderId, ct);
                if (rack is null || string.IsNullOrWhiteSpace(c.Parameter)) return false;
                if (Enum.TryParse<RackKind>(c.Parameter, true, out var wanted)) return wanted == kind;
                return string.Equals(rack.RackType, c.Parameter, StringComparison.OrdinalIgnoreCase);
            }
            case ConditionType.StationReady:
                return await PortReadyAsync(code, null, ct);
            case ConditionType.PlcOnline:
                return await PlcOnlineAsync(code, ct);
            case ConditionType.InventoryState:
            {
                var (occ, res) = await CountsAsync(loc, ct);
                return (c.Parameter ?? "").Trim().ToLowerInvariant() switch
                {
                    "empty" => !loc.ReconciliationRequired && occ == 0,
                    "occupied" => occ > 0,
                    "hasfreeslot" => loc.HasFreeSlot(occ, res),
                    "notunknown" => !loc.ReconciliationRequired,
                    _ => false,
                };
            }
            case ConditionType.RackBinding:
            {
                var rack = await FindRackAsync(loc.Id, kind, selection, orderId, ct);
                if (rack is null) return false;
                return (c.Parameter ?? "").Trim().ToLowerInvariant() switch
                {
                    "bound" => rack.ExternalRackId is not null,
                    "unbound" => rack.ExternalRackId is null,
                    _ => false,
                };
            }
            default:
                return false;
        }
    }

    /// <summary>
    /// CR-089 (project owner 2026-12-01): in the REAL operating mode the stock of a PLC station is not controlled - a station that asks for a rack to be taken away is served whether or not WCS records one there,
    /// and a station that receives is chosen without looking at what is recorded on it. Locations without a PLC (buffers, manual QC) stay controlled. The Simulator controls everything, as before.
    /// </summary>
    public async Task<bool> UntrackedAsync(string code, bool real, CancellationToken ct) => real && await locations.GetByCodeAsync(code, ct) is { RequiresPlcPermission: true };

    // CR-036: with a selection (Enforce) the model / manual-handling filter applies; without it the historical query is used.
    private Task<Rack?> FindRackAsync(Guid locationId, RackKind kind, RackSelection? selection, Guid? orderId, CancellationToken ct) =>
        orderId is { } id ? racks.FindForOrderAsync(id, locationId, StatusOf(kind), selection, ct)
        : selection is null ? racks.FindUnreservedAsync(locationId, StatusOf(kind), ct) : racks.FindUnreservedAsync(locationId, StatusOf(kind), selection, ct);

    /// <summary>All conditions must hold. CR-089: a condition about the stock of an uncontrolled station is not asked.</summary>
    public async Task<bool> AllAsync(IEnumerable<ConditionSpec> conditions, string defaultLocationCode, RackKind kind, CancellationToken ct = default, RackSelection? selection = null, Guid? orderId = null, bool real = false)
    {
        foreach (var c in conditions)
            if (!(IsStock(c.Type) && await UntrackedAsync(string.IsNullOrWhiteSpace(c.LocationCode) ? defaultLocationCode : c.LocationCode!, real, ct))
                && !await EvaluateAsync(c, defaultLocationCode, kind, ct, selection, orderId)) return false;
        return true;
    }

    /// <summary>Always-on rules for a SOURCE candidate: usable location, an unreserved rack of the kind, port ready and PLC online.</summary>
    public async Task<bool> SourceUsableAsync(string code, RackKind kind, IEnumerable<ConditionSpec> extra, Guid? orderId, CancellationToken ct = default, ModelContext? mc = null)
    {
        // CR-036: model / manual-QC guards (INV-M1, INV-M2, INV-M3, INV-M4 at run time). mc == null (legacy callers) or Mode Off = the historical behaviour.
        var sel = mc is null ? null : modelGuard.SelectionFor(mc.ProcessModelId);
        if (mc is not null && modelGuard.On && await locations.GetByCodeAsync(code, ct) is { } l)
        {
            var v = ModelGuard.LocationViolation(l, mc.ProcessModelId, LocationUse.Source);
            if (v is not null) { modelGuard.Report(v, $"source location {code}"); if (modelGuard.Enforcing) return false; }
        }
        var real = mc?.Real ?? false;
        var ok = await EvaluateAsync(new ConditionSpec(ConditionType.LocationEnabled), code, kind, ct)
                 && (await UntrackedAsync(code, real, ct) || await EvaluateAsync(new ConditionSpec(ConditionType.RackPresent), code, kind, ct, sel, orderId))
                 && await PortReadyAsync(code, orderId, ct) && await PlcOnlineAsync(code, ct)
                 && await AllAsync(extra, code, kind, ct, sel, orderId, real);
        // say WHY (Enforce: a rack was excluded; Warn: a rack would be excluded) - the rack query without the filter is only used to explain
        if (mc is not null && modelGuard.On && (sel is not null ? !ok : ok) && await locations.GetByCodeAsync(code, ct) is { } loc
            && await FindRackAsync(loc.Id, kind, null, orderId, ct) is { } any && ModelGuard.RackViolation(any, mc.ProcessModelId) is { } rv)
            modelGuard.Report(rv, $"rack at {code}");
        return ok;
    }

    /// <summary>Prefix of a waiting reason whose cause is a held port; the screen shows it as such.</summary>
    public const string PortHeld = "PORT_HELD:";

    /// <summary>
    /// Why the location the request came from cannot be used now, for the waiting reason shown to the operator. It repeats the checks of <see cref="SourceUsableAsync"/> in the same order and
    /// decides nothing. A held port is named with the state of the Station Transaction that holds it: "no rack" is only said when no usable rack is there.
    /// </summary>
    public async Task<string> SourceBlockerAsync(string code, RackKind kind, Guid orderId, CancellationToken ct, ModelContext? mc = null)
    {
        const string noRack = "No usable rack at the request location";
        var loc = await locations.GetByCodeAsync(code, ct);
        if (loc is null || !loc.Enabled) return $"The request location {code} is disabled or unknown";
        var untracked = await UntrackedAsync(code, mc?.Real ?? false, ct);   // CR-089
        if (!untracked && loc.ReconciliationRequired) return $"The request location {code} needs inventory reconciliation";
        var sel = mc is null ? null : modelGuard.SelectionFor(mc.ProcessModelId);
        if (!untracked && await FindRackAsync(loc.Id, kind, sel, orderId, ct) is null) return noRack;
        if (await routing.FindPortByLocationAsync(code, ct) is { } port)
        {
            if (!port.Enabled) return $"Port {port.Id} of the request location is disabled";
            if (await routing.GetActiveTransactionForPortAsync(port.Id, ct) is { } tx && tx.OrderId != orderId)
                return tx.State == StationTransactionState.HandoverCompleted
                    ? $"{PortHeld} port {port.Id} is held by a Station Transaction in HandoverCompleted: confirm that the AMR has left the port"
                    : $"{PortHeld} port {port.Id} is held by a Station Transaction in {tx.State}";
        }
        if (!await PlcOnlineAsync(code, ct)) return $"The PLC of {code} is offline or disabled";
        return noRack;   // a rack is there but a configured condition or model rule excludes it
    }

    /// <summary>
    /// CR-052: why one destination candidate cannot be used now, for the waiting reason shown to the operator. It repeats the checks of <see cref="DestinationUsableAsync"/> in the same order and
    /// decides nothing (it is only asked after no candidate was usable). A held port names the state of the Station Transaction and the order that holds it.
    /// </summary>
    public async Task<(bool PortHeld, string Reason)> DestinationBlockerAsync(string code, RackKind kind, IEnumerable<ConditionSpec> extra, Guid orderId, CancellationToken ct, ModelContext? mc = null)
    {
        (bool, string) Because(string why) => (false, $"{code}: {why}");
        var loc = await locations.GetByCodeAsync(code, ct);
        if (loc is not null && mc is not null && modelGuard.Enforcing && ModelGuard.LocationViolation(loc, mc.ProcessModelId, LocationUse.Destination) is { } violation)
            return Because($"excluded by the product model rule {violation}");
        if (loc is null || !loc.Enabled) return Because("disabled or unknown");
        if (!loc.Accepts(kind)) return Because($"does not accept {kind} racks");
        if (!StoresRacks(loc.Type)) return Because("is a position that stores no rack");
        var open = await UntrackedAsync(code, mc?.Real ?? false, ct);   // CR-089: only the reservations of running orders keep an uncontrolled station
        if (!open && loc.ReconciliationRequired) return Because("needs inventory reconciliation");
        var (occupied, reserved) = await CountsAsync(loc, ct);
        if (open) occupied = 0;
        if (!loc.HasFreeSlot(occupied, reserved)) return Because($"no free slot ({occupied} rack(s) and {reserved} reservation(s), capacity {loc.RackCapacity})");
        if (await routing.FindPortByLocationAsync(code, ct) is { } port)
        {
            if (!port.Enabled) return Because($"port {port.Id} is disabled");
            if (await routing.GetActiveTransactionForPortAsync(port.Id, ct) is { } tx && tx.OrderId != orderId)
                return (true, $"{code}: port {port.Id} is held by a Station Transaction in {tx.State}{(tx.OrderId is { } by ? $" of order {by.ToString("N")[..8]}" : "")}"
                    + (tx.State == StationTransactionState.HandoverCompleted ? ": confirm that the AMR has left the port" : ""));
        }
        if (!await PlcOnlineAsync(code, ct)) return Because("its PLC is offline or disabled");
        return await AllAsync(extra, code, kind, ct, null, orderId, mc?.Real ?? false) ? Because("not usable") : Because("a configured condition excludes it");
    }

    /// <summary>Always-on rules for a DESTINATION candidate: enabled, accepts the rack kind, free slot, port ready and PLC online.</summary>
    public async Task<bool> DestinationUsableAsync(string code, RackKind kind, IEnumerable<ConditionSpec> extra, Guid? orderId, CancellationToken ct = default, ModelContext? mc = null)
    {
        if (mc is not null && modelGuard.On && await locations.GetByCodeAsync(code, ct) is { } l)
        {
            var v = ModelGuard.LocationViolation(l, mc.ProcessModelId, LocationUse.Destination);
            if (v is not null) { modelGuard.Report(v, $"destination location {code}"); if (modelGuard.Enforcing) return false; }
        }
        return await DestinationChecksAsync(code, kind, extra, orderId, mc?.Real ?? false, ct);
    }

    private async Task<bool> DestinationChecksAsync(string code, RackKind kind, IEnumerable<ConditionSpec> extra, Guid? orderId, bool real, CancellationToken ct)
    {
        if (!await EvaluateAsync(new ConditionSpec(ConditionType.LocationEnabled), code, kind, ct)) return false;
        if (await UntrackedAsync(code, real, ct))
        {   // CR-089: what is recorded on the station does not count; the rack kind and one running order per slot still do
            var station = (await locations.GetByCodeAsync(code, ct))!;
            if (!station.Accepts(kind) || !StoresRacks(station.Type) || !station.HasFreeSlot(0, await reservations.CountActiveDestinationAsync(station.Id, ct))) return false;
        }
        else if (!await EvaluateAsync(new ConditionSpec(ConditionType.LocationAvailable), code, kind, ct)) return false;
        return await PortReadyAsync(code, orderId, ct) && await PlcOnlineAsync(code, ct) && await AllAsync(extra, code, kind, ct, null, orderId, real);
    }

    /// <summary>
    /// CR-073: can a rack be put down at the other station of an exchange? <paramref name="leaving"/> = racks the partner is about to take away (1 before the start, 0 afterwards),
    /// <paramref name="own"/> = destination reservations the asking leg already holds there. The port may be free or held by one of <paramref name="portOwners"/>.
    /// NULL = yes; otherwise why not.
    /// </summary>
    public async Task<string?> ExchangeDestinationBlockerAsync(string code, RackKind kind, int leaving, int own, IReadOnlyList<Guid> portOwners, CancellationToken ct, ModelContext? mc = null)
    {
        var loc = await locations.GetByCodeAsync(code, ct);
        if (loc is null || !loc.Enabled) return $"{code} is disabled or unknown";
        if (mc is not null && modelGuard.Enforcing && ModelGuard.LocationViolation(loc, mc.ProcessModelId, LocationUse.Destination) is { } violation) return $"{code} is excluded by the product model rule {violation}";
        if (!loc.Accepts(kind) || !StoresRacks(loc.Type)) return $"{code} does not accept {kind} racks";
        if (loc.ReconciliationRequired) return $"{code} needs inventory reconciliation";
        var (occupied, reserved) = await CountsAsync(loc, ct);
        if (!loc.HasFreeSlot(Math.Max(0, occupied - leaving), Math.Max(0, reserved - own))) return $"{code} has no free slot ({occupied} rack(s), {reserved} reservation(s), capacity {loc.RackCapacity})";
        if (await routing.FindPortByLocationAsync(code, ct) is { } port)
        {
            if (!port.Enabled) return $"port {port.Id} of {code} is disabled";
            if (await routing.GetActiveTransactionForPortAsync(port.Id, ct) is { } tx && !(tx.OrderId is { } by && portOwners.Contains(by)))
                return $"{PortHeld} port {port.Id} of {code} is held by a Station Transaction in {tx.State}";
        }
        return await PlcOnlineAsync(code, ct) ? null : $"the PLC of {code} is offline or disabled";
    }

    /// <param name="orderId">A transaction that already belongs to this order (for example the one opened by the PLC request) does not make the port busy for the order itself.</param>
    public async Task<bool> PortReadyAsync(string locationCode, Guid? orderId, CancellationToken ct)
    {
        var port = await routing.FindPortByLocationAsync(locationCode, ct);
        if (port is null) return true;                               // a location without a PLC port needs no handshake
        if (!port.Enabled) return false;
        var active = await routing.GetActiveTransactionForPortAsync(port.Id, ct);
        return active is null || (orderId is not null && active.OrderId == orderId);
    }

    public async Task<bool> PlcOnlineAsync(string locationCode, CancellationToken ct)
    {
        var port = await routing.FindPortByLocationAsync(locationCode, ct);
        if (port is null) return true;
        return await routing.IsPlcEnabledAsync(port.PlcId, ct) && link.IsOnline(port.PlcId) == true;   // unknown is treated as offline (safe)
    }

    private async Task<(int Occupied, int Reserved)> CountsAsync(Location loc, CancellationToken ct) =>
        (await racks.CountAtLocationAsync(loc.Id, ct), await reservations.CountActiveDestinationAsync(loc.Id, ct));
}
