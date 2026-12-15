using WCS.Domain.Common;
using WCS.Domain.Plc;
using WCS.Domain.Routing;

namespace WCS.Application.Routing;

/// <summary>
/// CR-010 configuration. Nothing here is a route: routes live in the database. These are technical switches and the lists that protect approved behaviour.
/// </summary>
public sealed class RouteEngineOptions
{
    public const string SectionName = "RouteEngine";

    /// <summary>Locations a configurable process may not use (validation refuses it). Data, not code. Empty by default since CR-073 removed the protection of A3/A4, D1/D2.</summary>
    public string[] ProtectedLocationCodes { get; set; } = [];

    /// <summary>PLC register value -> location code for Rack_Full / Rack_Empty (D1510 / D1512). Confirmed values only: 1..4 = A1..A4. Never extended automatically.</summary>
    public Dictionary<string, string> PlcLocationCodes { get; set; } = new();

    /// <summary>CR-035 (D-11/D-12): when true a request is only accepted for a Published process version that is also Ready. Default false = behaviour unchanged (feature flag; existing deployments keep working).</summary>
    public bool EnforceReadiness { get; set; }

    /// <summary>
    /// CR-079: true (default) = an order that chooses its destination among candidates may put a rack down at a PLC station only while that station asks to receive one
    /// (an open delivery order of the station, or a recorded receive request), and it takes a rack only when it already has a destination. false = the behaviour before CR-079.
    /// </summary>
    public bool RequireReceiveRequest { get; set; } = true;

    /// <summary>
    /// CR-099 (project owner, decides OQ-58): true (default) = a request that waits only for a source rack or a destination does NOT hold back the younger requests of its Queue Ordering Scope: they are
    /// served when they can be, and the older one is looked at first in every pass, so it is served first as soon as its resource is there. false = strict first-in first-out as in CR-040 (D-13).
    /// </summary>
    public bool PassOrdersBlockedForResources { get; set; } = true;

    /// <summary>
    /// CR-138 (project owner 2026-12-06: "handle it like the reference app"): false (default) = no FIFO queue by scope. A request is never held behind an older one and never waits for a declared
    /// scope (SCOPE_UNDETERMINED is gone); the resources are still protected by the reservations of rack and slot, so two orders never take the same one. The arrival number stays for display.
    /// true = the strict FIFO of CR-040 / CR-099 inside a Queue Ordering Scope.
    /// </summary>
    public bool FifoQueueEnabled { get; set; }

    /// <summary>CR-101 (project owner): a station that raises its request again within this time of the last counted one is not counted (a bouncing signal).</summary>
    public int RequestRepeatSeconds { get; set; } = 5;

    /// <summary>CR-135 (project owner, proposal 3): at WCS start and when a PLC link comes back, a clean station (no open step, no open order, no write waiting) whose AGV_ or Mission_Feedback register still holds a value is cleared to 0 through the guarded write path. false = never.</summary>
    public bool ClearStaleOutputs { get; set; } = true;

    /// <summary>CR-135: how many times WCS creates again, by itself, the order of a station that still holds the same request after the order FAILED for a system cause before any rack was picked. 0 = never (an Admin or Operator decides).</summary>
    public int AutoRecreateMax { get; set; } = 2;
    /// <summary>CR-135: WCS waits this long after the order failed before it creates it again.</summary>
    public int AutoRecreateDelaySeconds { get; set; } = 30;

    /// <summary>CR-100 (project owner): a Mission_Feedback of an order that has ended is not written any more once it has waited this long.</summary>
    public int StaleWriteSeconds { get; set; } = 30;

    /// <summary>CR-107 (project owner, as the test app): a warning when the AMR has not arrived after this time.</summary>
    public int AgvWaitWarningSeconds { get; set; } = 30;
    /// <summary>CR-107: a warning when the PLC has not permitted / completed after this time.</summary>
    public int PlcWaitWarningSeconds { get; set; } = 10;
    /// <summary>CR-107: without the last "left" callback, an RCS task status 9 (completed) this long after the drop was released counts as the AMR having left.</summary>
    public int ExitByStatusSeconds { get; set; } = 5;

    /// <summary>CR-163 (diagnostic log only): a warning when the AMR has not left this long after continueTask was permitted. 0 = no warning.</summary>
    public int ContinueWaitWarningSeconds { get; set; } = 180;
    /// <summary>CR-163: an error-level log (the step is still not touched) after this long. 0 = none.</summary>
    public int ContinueWaitCriticalSeconds { get; set; } = 600;
    /// <summary>CR-163: while a step waits for "left", the RCS task status is read this often and LOGGED (read only; nothing is decided from it). 0 = off.</summary>
    public int StatusProbeSeconds { get; set; } = 30;
    /// <summary>CR-163: an unchanged RCS task status is logged again after this long; a changed one is logged at once.</summary>
    public int StatusLogRepeatSeconds { get; set; } = 300;

    /// <summary>CR-108 (project owner): an order of a physical PLC request is sent to the RCS only while the station it takes from still asks (1) and the PLC station it brings to still asks (2).
    /// A waiting order whose station withdrew is cancelled; false = the behaviour before CR-108.</summary>
    public bool CancelWaitingOnWithdraw { get; set; } = true;

    /// <summary>
    /// CR-040 (D-12): every version published from now on accepts a request only when Ready, and its requests go through the queue. Default true. Versions published before keep
    /// their behaviour (the flag is stored per process at publication).
    /// </summary>
    public bool NewPublicationsRequireReadiness { get; set; } = true;

    /// <summary>CR-042 (OQ-42-04): minutes after which the oldest waiting request of a queue scope is reported as stalled. Nothing is cancelled or overtaken. 0 = no warning.</summary>
    public int QueueStallWarningMinutes { get; set; } = 10;

    /// <summary>CR-046 (F2): the first leg of an order reserves no destination while its AGV has a leg without one (Legacy dispatch). false = the behaviour before CR-046.</summary>
    public bool DeferDestinationWhileAgvNeedsOne { get; set; } = true;
}

/// <summary>Persistence of the routing aggregates. Implemented in Infrastructure; every method takes part in the current unit of work.</summary>
public interface IRoutingRepository
{
    // ---- processes
    Task<BusinessProcess?> GetProcessAsync(Guid id, CancellationToken ct = default);
    Task<BusinessProcess?> GetProcessByCodeAsync(string code, CancellationToken ct = default);
    Task<IReadOnlyList<BusinessProcess>> ListProcessesAsync(CancellationToken ct = default);
    void Add(BusinessProcess process);
    Task<BusinessProcessVersion?> GetVersionAsync(Guid id, CancellationToken ct = default);
    Task<IReadOnlyList<BusinessProcessVersion>> ListVersionsAsync(Guid processId, CancellationToken ct = default);
    Task<BusinessProcessVersion?> GetPublishedVersionAsync(Guid processId, CancellationToken ct = default);
    /// <summary>Enabled processes with a Published version whose request type / rack kind / trigger location match. Used to select the process of a request.</summary>
    Task<IReadOnlyList<(BusinessProcess Process, BusinessProcessVersion Version)>> FindPublishedAsync(RequestType type, RackKind? kind, string locationCode, CancellationToken ct = default);
    void Add(BusinessProcessVersion version);
    // CR-055 / CR-056: removal of process configuration (finished orders keep their own copy of the definition)
    Task<IReadOnlyList<string>> ListPortsHeldByProcessAsync(Guid processId, CancellationToken ct = default);
    Task<int> CountOrdersOfProcessAsync(Guid processId, bool openOnly, CancellationToken ct = default);
    Task<bool> IsVersionUsedByOrderAsync(Guid versionId, CancellationToken ct = default);
    void Remove(BusinessProcess process);
    void Remove(BusinessProcessVersion version);
    /// <summary>CR-036 (A.1): true when a Published version uses the location as trigger, candidate, waiting position or in a condition (the condition test is a conservative text match).</summary>
    Task<bool> IsLocationReferencedByPublishedAsync(string locationCode, CancellationToken ct = default);

    // ---- orders and legs
    Task<TransportOrder?> GetOrderAsync(Guid id, CancellationToken ct = default);   // includes legs
    Task<TransportOrder?> GetOrderByRequestKeyAsync(string requestKey, CancellationToken ct = default);
    /// <summary>CR-101: an order that has not ended whose request key starts with this text (the requests of one physical PLC station).</summary>
    Task<TransportOrder?> FindOpenOrderByKeyPrefixAsync(string prefix, CancellationToken ct = default);
    /// <summary>CR-132: every order that has not ended whose request key starts with this text, oldest first, with its legs.</summary>
    Task<IReadOnlyList<TransportOrder>> ListOpenOrdersByKeyPrefixAsync(string prefix, CancellationToken ct = default);
    void Add(TransportOrder order);
    void Add(TransportLeg leg);
    Task<TransportLeg?> GetLegAsync(Guid id, CancellationToken ct = default);
    Task<TransportLeg?> GetActiveLegForAgvAsync(Guid agvId, CancellationToken ct = default);
    /// <summary>CR-046 (F1): serialises, until the transaction ends, every decision that gives an AGV a job (Phase 1 task or leg).</summary>
    Task LockAgvAsync(Guid agvId, CancellationToken ct = default);
    /// <summary>CR-046 (F2): a leg of this rack kind (so of the same AGV in Legacy dispatch), pending or running, that has no destination yet.</summary>
    Task<bool> HasLegWithoutDestinationAsync(WCS.Domain.Common.RackKind kind, CancellationToken ct = default);
    /// <summary>CR-028: legs that are on their way (an AGV chosen by WCS, or sent to the RCS) and not finished. Legacy legs carry an AgvId; RcsManaged legs are sent (task code / in progress) with no AgvId.</summary>
    Task<int> CountInFlightLegsByModeAsync(bool rcsManaged, CancellationToken ct = default);
    /// <summary>CR-092: unfinished legs without a WCS AGV that belong to Real orders of a process fixed to an AMR (they are not legs of the RcsManaged dispatch).</summary>
    Task<int> CountFixedAmrLegsAsync(CancellationToken ct = default);
    /// <summary>CR-028: legs of RcsManaged dispatch that were sent to the RCS (task code set, no AgvId) and are not finished: their AMR is asked from the RCS.</summary>
    Task<IReadOnlyList<Guid>> ListManagedLegIdsToSyncAsync(int take, CancellationToken ct = default);
    Task<IReadOnlyList<Guid>> ListOpenOrderIdsAsync(int take, CancellationToken ct = default);
    /// <summary>CR-040: serializes queue decisions of one key until the surrounding transaction ends.</summary>
    Task LockQueueAsync(string key, CancellationToken ct = default);
    /// <summary>CR-040: the next value of the database queue sequence.</summary>
    Task<long> NextQueueSequenceAsync(CancellationToken ct = default);
    /// <summary>CR-040: the oldest open request of the scope, older than <paramref name="sequence"/>, that still has to be given a resource (not dispatched yet, between two legs, or a leg without destination).</summary>
    Task<TransportOrder?> FindOlderWaitingInScopeAsync(string scope, long sequence, CancellationToken ct = default, Guid? except = null, bool passBlocked = false);
    /// <summary>CR-099: an older request of the scope that waits only for a source rack or a destination (so a younger one may pass it).</summary>
    Task<IReadOnlyList<TransportOrder>> ListOlderBlockedForResourcesInScopeAsync(string scope, long sequence, CancellationToken ct = default, Guid? except = null);
    // CR-079: receive requests of stations
    /// <summary>The oldest delivery order of the station that has not started (it is the station's request to receive a rack of that kind).</summary>
    Task<TransportOrder?> FindWaitingDeliveryOrderAsync(string locationCode, RackKind kind, CancellationToken ct = default);
    Task<StationReceiveRequest?> FindOpenReceiveRequestAsync(string locationCode, CancellationToken ct = default);
    void Add(StationReceiveRequest request);
    /// <summary>Orders of the kind that have not started and are not part of an exchange.</summary>
    Task<IReadOnlyList<TransportOrder>> ListUnstartedOrdersAsync(RackKind kind, CancellationToken ct = default);
    // CR-073: exchange orders
    /// <summary>Open orders of the exchange group that are not paired and have no leg, oldest first.</summary>
    Task<IReadOnlyList<Guid>> ListUnpairedExchangeOrderIdsAsync(string exchangeGroup, CancellationToken ct = default);
    /// <summary>The other order of an exchange.</summary>
    Task<TransportOrder?> GetExchangePartnerAsync(Guid exchangeId, Guid orderId, CancellationToken ct = default);
    /// <summary>True while any order of any exchange is unfinished (including one under reconciliation).</summary>
    Task<bool> HasOpenExchangeAsync(CancellationToken ct = default);
    /// <summary>CR-040: true when an older request of the scope still has a leg that was not sent to the AGV system.</summary>
    Task<bool> HasOlderUnsentLegInScopeAsync(string scope, long sequence, CancellationToken ct = default);
    Task<IReadOnlyList<Guid>> ListReadyLegIdsAsync(int take, CancellationToken ct = default);
    /// <param name="archived">CR-114: false (default) = the orders shown in the lists; true = the history.</param>
    Task<(IReadOnlyList<TransportOrder> Items, int Total)> QueryOrdersAsync(OrderState? state, int skip, int take, CancellationToken ct = default, bool archived = false);
    /// <summary>CR-114: finished orders, not in the history yet, that finished before <paramref name="finishedBefore"/> (tracked, with legs, oldest first).</summary>
    Task<IReadOnlyList<TransportOrder>> ListOrderArchiveCandidatesAsync(DateTimeOffset finishedBefore, int take, CancellationToken ct = default);
    void Add(RoutingEvent e);
    /// <summary>CR-042: the newest event of this kind recorded for a leg.</summary>
    Task<RoutingEvent?> GetLastLegEventAsync(Guid legId, string kind, CancellationToken ct = default);
    /// <summary>CR-042: true when the order already has an event of this kind recorded at or after the given time.</summary>
    Task<bool> HasOrderEventSinceAsync(Guid orderId, string kind, DateTimeOffset since, CancellationToken ct = default);
    /// <summary>CR-042: every queued order that is Waiting, in queue order.</summary>
    Task<IReadOnlyList<TransportOrder>> ListWaitingQueuedOrdersAsync(int take, CancellationToken ct = default);
    /// <summary>Writes pending changes inside the current unit of work (needed when two updates must reach the database in a fixed order).</summary>
    Task FlushAsync(CancellationToken ct = default);
    Task<IReadOnlyList<RoutingEvent>> ListEventsAsync(Guid orderId, int take, CancellationToken ct = default);

    // ---- station transactions
    Task<StationTransaction?> GetTransactionAsync(Guid id, CancellationToken ct = default);
    Task<StationTransaction?> GetActiveTransactionForPortAsync(string portId, CancellationToken ct = default);
    Task<StationTransaction?> GetTransactionByRequestIdAsync(string plcId, string requestId, CancellationToken ct = default);
    Task<IReadOnlyList<StationTransaction>> ListTransactionsAsync(bool activeOnly, string? plcId, Guid? orderId, int take, CancellationToken ct = default);
    void Add(StationTransaction tx);

    // ---- ports (PLC stations linked to a location)
    Task<PlcStation?> FindPortByLocationAsync(string locationCode, CancellationToken ct = default);
    Task<PlcStation?> GetPortAsync(string portId, CancellationToken ct = default);
    /// <summary>True when the port has IO points and every one of them is Approved by the PLC engineer. Physical operations are refused otherwise.</summary>
    Task<bool> IsPortMappingApprovedAsync(string portId, CancellationToken ct = default);
    Task<bool> IsPlcEnabledAsync(string plcId, CancellationToken ct = default);
    /// <summary>CR-040: enabled ports that are linked to a location.</summary>
    Task<IReadOnlyList<PlcStation>> ListLinkedPortsAsync(CancellationToken ct = default);
    /// <summary>CR-040: the PLC → WCS points of a station, as the IO configuration declares them (read only).</summary>
    Task<IReadOnlyList<StationIoPoint>> ListPlcInputPointsAsync(string stationId, CancellationToken ct = default);
    /// <summary>CR-077: every IO point of a station (both directions), as the IO configuration declares them (read only).</summary>
    Task<IReadOnlyList<StationIoPoint>> ListStationPointsAsync(string stationId, CancellationToken ct = default);
    /// <summary>CR-040: the request key of an open transport order that uses the rack (null = none).</summary>
    Task<string?> FindOrderOwningRackAsync(Guid rackId, CancellationToken ct = default);
    /// <summary>CR-157: ids of the open orders that have a leg not yet finished from or to the location (code). Read only.</summary>
    Task<IReadOnlyList<Guid>> ListOpenOrderIdsAtLocationAsync(string locationCode, CancellationToken ct = default);
    /// <summary>CR-158: whether a leg not yet finished is carried by this robot code (the AGV table keeps its code and number while it is). Read only.</summary>
    Task<bool> HasOpenLegWithRobotAsync(string robotCode, CancellationToken ct = default);
}

/// <summary>Whether the link to a PLC is currently up (read from the PLC runtime). Null = unknown.</summary>
public interface IPlcLinkStatus
{
    bool? IsOnline(string plcId);
}

public enum LegDispatchOutcome { Accepted = 1, Blocked = 2, Rejected = 3, Unknown = 4 }

public sealed record LegDispatchRequest(Guid LegId, string RequestCode, string? RobotCode, RackKind RackKind, string SourceLocationCode, string? DestinationLocationCode, DateTimeOffset? OrderCreatedAt = null);

public sealed record LegDispatchResult(LegDispatchOutcome Outcome, string? AgvTaskCode, string? Reason);

/// <summary>
/// Sends one Leg to the AGV fleet. The only implementation today drives the simulator: the RCS task template for configurable legs is not confirmed
/// (open question Q-MLEG-1), so a real adapter is deliberately not provided. Business logic depends only on this contract.
/// </summary>
public interface ILegDispatcher
{
    Task<LegDispatchResult> DispatchAsync(LegDispatchRequest request, CancellationToken ct = default);
    Task<LegDispatchResult> ContinueAsync(string requestCode, string? agvTaskCode, string destinationLocationCode, CancellationToken ct = default);
    /// <summary>CR-028: asks the RCS which AMR carries the leg (queryTaskStatus, `agvCode` "exists when the task has been assigned"). Default: inconclusive (an adapter that cannot ask reports nothing).</summary>
    Task<WCS.Application.Abstractions.RcsTaskInfo> QueryAsync(string requestCode, CancellationToken ct = default) =>
        Task.FromResult(new WCS.Application.Abstractions.RcsTaskInfo(WCS.Application.Abstractions.RcsTaskStatus.Unknown, null, null));
}
