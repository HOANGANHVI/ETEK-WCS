using System.Text.Json;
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

/// <summary>CR-086: the RCS position of one WCS location and the point where the AMR waits before it (the position name the callbacks carry).</summary>
public sealed record RcsPlanLocation(string PositionCode, string PositionType, string WaitPosition);

/// <summary>CR-086: where the PLC values of a Real order come from when the PLC simulation is off. Off = no physical PLC; Shadow = read it, write nothing and send no continueTask; Live = the real cycle.</summary>
public static class RealPlcModes { public const string Off = "Off", Shadow = "Shadow", Live = "Live"; }

/// <param name="Locations">CR-086: every station and buffer of the process. Empty = one fixed route, the positions of the pick and drop parts.</param>
/// <param name="AmrNumbers">CR-086: RCS robot code → the number written to Mission_Feedback (1-3). A robot that is not listed is reported as 10.</param>
/// <param name="SkipReceiveRequest">The destination station does not have to ask for the rack; being free is enough.</param>
/// <param name="AllowSimulatedPlcInReal">Signals of the PLC SIMULATION may drive this process in Real mode: real AMRs then move on a person's click.</param>
/// <param name="ManualTrigger">CR-107 (project owner, as the test app): a PLC request waits for an operator to create the task, and the PLC permission waits for an operator to send continueTask. Set in the common configuration.</param>
/// <param name="AgvCode">CR-092: the AMR this process is fixed to; it is sent as agvCode, even while that AMR is busy (the RCS queues). Empty = no agvCode, the RCS chooses. Always the process's own, never the common configuration's.</param>
public sealed record RcsPlanDefinition(string TaskTyp, RcsPlanPhase Pick, RcsPlanPhase Drop, bool SkipReceiveRequest = false, bool AllowSimulatedPlcInReal = true, string? AgvCode = null,
    Dictionary<string, RcsPlanLocation>? Locations = null, string RealPlc = RealPlcModes.Off, Dictionary<string, int>? AmrNumbers = null, bool UseCommon = false, bool ManualTrigger = false)
{
    /// <summary>CR-088 (project owner): the code under which the common configuration is stored; it is not a process.</summary>
    public const string CommonCode = "*";

    /// <summary>CR-088 (project owner): at a location the AMR is sent to the position with the location's code and waits at "code_1", for a pick as for a drop.</summary>
    public static RcsPlanLocation Convention(string code) => new(code, "00", code + "_1");

    public RcsPlanLocation? Location(string code) => Locations?.FirstOrDefault(x => string.Equals(x.Key, code, StringComparison.OrdinalIgnoreCase)).Value;

    /// <summary>The pick or drop part at one location: the methods and the sub task of the phase, the positions of the location when the plan lists it.</summary>
    public RcsPlanPhase At(LegPhase phase, string code)
    {
        var part = phase == LegPhase.Pick ? Pick : Drop;
        return (Location(code) ?? (UseCommon ? Convention(code) : null)) is { } l ? part with { PositionCode = l.PositionCode, PositionType = l.PositionType, ArrivePosition = l.WaitPosition, LeftPosition = l.WaitPosition } : part;
    }
}

/// <summary>CR-101: a station that still holds the request of an order that failed or was cancelled.</summary>
public sealed record PendingPlcRequest(string Station, int Value, Guid OrderId, string RequestKey, string ProcessCode, string State, string? Reason, DateTimeOffset At);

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
    // CR-086: the physical PLC
    Task<PlcSignalMemory?> GetSignalAsync(string station, string signal, CancellationToken ct = default);
    void Add(PlcSignalMemory memory);
    void Add(PlcWriteRecord write);
    Task<IReadOnlyList<PlcWriteRecord>> OpenWritesAsync(CancellationToken ct = default);
    Task<PlcWriteRecord?> GetWriteAsync(Guid id, CancellationToken ct = default);
    Task<PlcWriteRecord?> LastWriteAsync(string station, string signal, Guid orderId, CancellationToken ct = default);
    Task<IReadOnlyList<PlcWriteRecord>> RecentWritesAsync(int take, CancellationToken ct = default);
    Task<IReadOnlyList<PlcSignalMemory>> ListSignalsAsync(CancellationToken ct = default);
}

/// <summary>CR-083: the RCS plans of the processes: read by the dispatcher and the engine, edited by an Admin.</summary>
public sealed class RcsPlanService(IUnitOfWork uow, IRcsPlanRepository repo, IRoutingRepository routing, IClock clock, IAuditLog audit)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly RcsPlanPhase NoPhase = new("", "", "", "", "", "", "");

    public static RcsPlanDefinition Read(ProcessRcsPlan row) => JsonSerializer.Deserialize<RcsPlanDefinition>(row.PlanJson, Json)!;

    /// <summary>The enabled plan of a process as it runs (CR-088: completed from the common configuration); NULL = the process runs as every other one.</summary>
    public async Task<RcsPlanDefinition?> EnabledAsync(string processCode, CancellationToken ct = default) =>
        await repo.GetAsync(processCode, ct) is { Enabled: true } row ? await ResolveAsync(row, ct) : null;

    /// <summary>CR-088: a process that uses the common configuration takes everything from it, except its own physical PLC mode, an own taskTyp when given and its exception locations.</summary>
    public async Task<RcsPlanDefinition?> ResolveAsync(ProcessRcsPlan row, CancellationToken ct = default)
    {
        var own = Read(row);
        if (!own.UseCommon) return own;
        if (await repo.GetAsync(RcsPlanDefinition.CommonCode, ct) is not { } stored) return null;
        var common = Read(stored);
        var places = new Dictionary<string, RcsPlanLocation>(StringComparer.OrdinalIgnoreCase);
        foreach (var (code, l) in common.Locations ?? []) places[code] = l;
        foreach (var (code, l) in own.Locations ?? []) places[code] = l;
        return common with { TaskTyp = own.TaskTyp.Length > 0 ? own.TaskTyp : common.TaskTyp, Locations = places.Count == 0 ? null : places, RealPlc = own.RealPlc, AgvCode = own.AgvCode, UseCommon = true };
    }

    /// <summary>The enabled plans as they run.</summary>
    public async Task<IReadOnlyList<(string ProcessCode, RcsPlanDefinition Plan)>> EnabledPlansAsync(CancellationToken ct = default)
    {
        var result = new List<(string, RcsPlanDefinition)>();
        foreach (var row in (await repo.ListAsync(ct)).Where(x => x.Enabled && x.ProcessCode != RcsPlanDefinition.CommonCode).ToList())
            if (await ResolveAsync(row, ct) is { } plan) result.Add((row.ProcessCode, plan));
        return result;
    }

    public async Task<RcsPlanView?> CommonAsync(CancellationToken ct = default) =>
        await repo.GetAsync(RcsPlanDefinition.CommonCode, ct) is { } row ? new RcsPlanView(row.ProcessCode, false, Read(row), row.UpdatedAt, row.UpdatedBy) : null;

    /// <summary>
    /// CR-098 (project owner): the number written to Mission_Feedback for an AMR - 1, 2 or 3, "10" when there is none. WCS numbers the AMRs itself, in the order it first meets them, and keeps the number:
    /// a number entered by an Admin (or given before) for the robot code is used wherever it stands; otherwise the next free one is given and saved in the table the process uses (the common one, or its own).
    /// A fourth AMR gets no number (10). Staged in the caller's unit of work.
    /// </summary>
    /// <summary>CR-126 (project owner 2026-12-04): at most 9 numbered AMRs; Mission_Feedback = 10 means an error (also for a tenth AMR).</summary>
    public const int MaxAmrNumber = 9;

    public async Task<int> AmrNumberAsync(string processCode, string robotCode, CancellationToken ct = default)
    {
        var robot = (robotCode ?? "").Trim();
        if (robot.Length == 0 || await repo.GetAsync(processCode, ct) is not { } own) return 10;
        var table = Read(own).UseCommon ? await repo.GetAsync(RcsPlanDefinition.CommonCode, ct) : own;
        if (table is null) return 10;
        static int Of(Dictionary<string, int>? numbers, string code) => numbers?.FirstOrDefault(x => string.Equals(x.Key, code, StringComparison.OrdinalIgnoreCase)) is { Value: > 0 } n ? n.Value : 0;
        var plan = Read(table);
        if (Of(plan.AmrNumbers, robot) is > 0 and var here) return here;
        var all = (await repo.ListAsync(ct)).Select(row => Read(row).AmrNumbers).ToList();
        var number = all.Select(n => Of(n, robot)).FirstOrDefault(n => n > 0);
        if (number == 0)
        {
            var used = all.SelectMany(n => n?.Values ?? Enumerable.Empty<int>()).ToHashSet();
            number = Enumerable.Range(1, MaxAmrNumber).FirstOrDefault(n => !used.Contains(n));   // CR-126: 1..9 in the order the AMRs are met; 10 stays the error value
        }
        if (number == 0) return 10;
        var numbers = new Dictionary<string, int>(plan.AmrNumbers ?? [], StringComparer.OrdinalIgnoreCase) { [robot] = number };
        table.Save(table.Enabled, JsonSerializer.Serialize(plan with { AmrNumbers = numbers }, Json), "WCS", clock.UtcNow);
        return number;
    }

    /// <summary>CR-108: the last PLC_MissionRequest WCS read at the PLC station of a location; NULL = no PLC station or never read.</summary>
    public async Task<int?> RequestValueAtAsync(string locationCode, CancellationToken ct = default) =>
        await routing.FindPortByLocationAsync(locationCode, ct) is { } port ? (await repo.GetSignalAsync(port.Id, PlcSignalNames.MissionRequest, ct))?.Value : null;

    /// <summary>CR-107: the manual trigger mode of the common configuration.</summary>
    public async Task<bool> ManualTriggerAsync(CancellationToken ct = default) => (await CommonAsync(ct))?.Plan.ManualTrigger ?? false;

    public async Task<bool> AnyEnabledAsync(CancellationToken ct = default) => (await repo.ListAsync(ct)).Any(x => x.Enabled && x.ProcessCode != RcsPlanDefinition.CommonCode);

    public async Task<IReadOnlyList<RcsPlanView>> ListAsync(CancellationToken ct = default) =>
        (await repo.ListAsync(ct)).Where(x => x.ProcessCode != RcsPlanDefinition.CommonCode).Select(x => new RcsPlanView(x.ProcessCode, x.Enabled, Read(x), x.UpdatedAt, x.UpdatedBy)).ToList();

    /// <summary>
    /// CR-101 (project owner): the requests that wait for a person - the station still holds the value whose order failed or was cancelled. Nothing is created from it by itself; an Admin creates it again
    /// (<see cref="AcceptRequestAgainAsync"/>) or refuses. A station whose signal went back to 0, or was raised again, is not listed.
    /// </summary>
    public Task<IReadOnlyList<PendingPlcRequest>> PendingRequestsAsync(CancellationToken ct = default) => uow.ExecuteAsync<IReadOnlyList<PendingPlcRequest>>(async t =>
    {
        var list = new List<PendingPlcRequest>();
        foreach (var row in await repo.ListSignalsAsync(t))
            if (await PendingOfAsync(row, t) is { } pending) list.Add(pending);
        return list;
    }, ct);

    private async Task<PendingPlcRequest?> PendingOfAsync(PlcSignalMemory row, CancellationToken t)
    {
        if (row.Signal != PlcSignalNames.MissionRequest || row.Value == 0) return null;
        // CR-107: manual trigger mode - a request waits for an operator to create the task
        if (row.Note?.StartsWith(PlcSignalMemory.ManualCreateNote, StringComparison.Ordinal) == true) return new PendingPlcRequest(row.Station, row.Value, Guid.Empty, "", "", "Manual", null, row.ChangedAt);
        if (row.OrderId is not { } id) return null;
        if (await routing.GetOrderAsync(id, t) is not { State: OrderState.Failed or OrderState.Cancelled } order) return null;
        // the order of the value that stands there NOW: its request key carries the time of that value
        if (!order.RequestKey.EndsWith($":{row.ChangedAt.UtcDateTime:yyyyMMddHHmmssfff}-{row.Value}", StringComparison.Ordinal)) return null;
        return new PendingPlcRequest(row.Station, row.Value, order.Id, order.RequestKey, order.ProcessCode, order.State.ToString(), order.StateReason, order.UpdatedAt);
    }

    /// <summary>CR-123: the station whose PLC_MissionRequest still stands for this failed or cancelled order (the CR-101 condition); NULL = the order cannot be created again. Inside the caller's unit of work.</summary>
    public async Task<string?> RecreatableAtAsync(Guid orderId, CancellationToken t)
    {
        foreach (var row in await repo.ListSignalsAsync(t))
            if (row.OrderId == orderId && await PendingOfAsync(row, t) is { OrderId: var id } && id == orderId) return row.Station;
        return null;
    }

    /// <summary>
    /// CR-123 (project owner 2026-12-03): "Create the order again" from the order detail, for an Operator or an Admin. Only while the station still holds the same value (CR-101); never for an order that
    /// waits for a person (reconciliation) and never by itself. The old order keeps its history; the next pass of the real cycle takes the value as a new request (as CR-101 "create again").
    /// </summary>
    public async Task<string> RecreateOrderAsync(ActorInfo actor, Guid orderId, CancellationToken ct = default)
    {
        if (actor.Role is not (UserRole.Admin or UserRole.Operator)) throw AppException.Forbidden("FORBIDDEN", "Only an Operator or an Admin creates an order again.");
        var (station, key) = await uow.ExecuteAsync(async t =>
        {
            var order = await routing.GetOrderAsync(orderId, t) ?? throw AppException.NotFound("ORDER_NOT_FOUND", "Transport Task not found.");
            foreach (var row in await repo.ListSignalsAsync(t))
                if (row.OrderId == orderId && await PendingOfAsync(row, t) is { } pending && pending.OrderId == orderId
                    && await repo.GetSignalAsync(row.Station, PlcSignalNames.MissionRequest, t) is { } tracked)   // the row the unit of work saves
                {
                    tracked.Offer(clock.UtcNow);
                    routing.Add(new RoutingEvent(orderId, null, null, "ORDER_RECREATE_REQUESTED", $"PLC_MissionRequest = {row.Value} of {row.Station} taken again by {actor.Username}", actor.Username, clock.UtcNow));
                    return (row.Station, order.RequestKey);
                }
            throw AppException.Rejected("ORDER_NOT_RECREATABLE", $"The order {order.RequestKey} cannot be created again: it is not failed or cancelled, or its station no longer holds the same request.");
        }, ct);
        await audit.WriteAsync(new AuditRecord("ROUTING_ORDER_RECREATE", actor.Username, actor.Role.ToString(), "TransportOrder", orderId.ToString(), AuditResult.Success, $"{key}: PLC_MissionRequest of {station} taken again", IpAddress: actor.IpAddress), ct);
        return station;
    }

    /// <summary>
    /// CR-135 (project owner, proposal 2): the station still holds the request whose order FAILED (never a cancelled order: a person did that) before any rack was picked, and it has waited
    /// <paramref name="delay"/>: WCS takes the request as a new one, at most <paramref name="max"/> times per standing request. Returns the stations and the request keys it did this for.
    /// </summary>
    public Task<IReadOnlyList<(string Station, string RequestKey)>> AutoRecreateAsync(PlcActivationState state, IReadOnlySet<string> stations, int max, TimeSpan delay, CancellationToken ct = default) =>
        uow.ExecuteAsync<IReadOnlyList<(string, string)>>(async t =>
        {
            var done = new List<(string, string)>();
            foreach (var row in await repo.ListSignalsAsync(t))
            {
                if (row.Signal != PlcSignalNames.MissionRequest || !stations.Contains(row.Station)) continue;
                if (row.Value == 0) { state.ResetRecreated(row.Station); continue; }
                if (max <= 0) continue;
                if (state.HasRecreated(row.Station) && row.OrderId is { } known && await routing.GetOrderAsync(known, t) is { State: OrderState.Completed }) { state.ResetRecreated(row.Station); continue; }
                if (await PendingOfAsync(row, t) is not { State: "Failed", OrderId: var id } pending || id == Guid.Empty) continue;
                if (await routing.GetOrderAsync(id, t) is not { RacksHeld: false } order || clock.UtcNow - order.UpdatedAt < delay) continue;
                if (!state.CanRecreate(row.Station, max)) continue;
                if (await repo.GetSignalAsync(row.Station, PlcSignalNames.MissionRequest, t) is not { } tracked) continue;
                tracked.Offer(clock.UtcNow);
                routing.Add(new RoutingEvent(id, null, null, "ORDER_AUTO_RECREATED", $"PLC_MissionRequest = {row.Value} of {row.Station} taken again by WCS", "WCS", clock.UtcNow));
                state.NoteRecreated(row.Station);
                done.Add((row.Station, pending.RequestKey));
            }
            return done;
        }, ct);

    /// <summary>CR-101: the Admin does not want the failed or cancelled order again.</summary>
    public async Task DismissRequestAsync(ActorInfo actor, string station, CancellationToken ct = default)
    {
        if (!actor.IsAdmin) throw AppException.Forbidden("RCS_DIAG_ADMIN_ONLY", "RCS plans are for Administrators only.");
        var id = (station ?? "").Trim().ToUpperInvariant();
        var orderKey = await uow.ExecuteAsync(async t =>
        {
            if (await repo.GetSignalAsync(id, PlcSignalNames.MissionRequest, t) is not { } row || await PendingOfAsync(row, t) is not { } pending)
                throw AppException.Rejected("PLC_REQUEST_NOT_PENDING", $"No request of station {id} waits for a confirmation.");
            row.Dismiss($"DISMISSED: not created again ({actor.Username})");
            return pending.RequestKey;
        }, ct);
        await audit.WriteAsync(new AuditRecord("PLC_REQUEST_DISMISS", actor.Username, actor.Role.ToString(), "PlcStation", id, AuditResult.Success, $"{orderKey} is not created again", IpAddress: actor.IpAddress), ct);
    }

    /// <summary>
    /// CR-097 (project owner): takes the PLC_MissionRequest that stands at a station as a new request - for a value WCS saw before it watched the station, or whose order failed. Only this signal: an old
    /// PLC_ReaddyTranfer or PLC_MissionCompleted is never taken again (it could let an AMR into a station). Refused while the order that value created is not finished. Nothing is written to the PLC here;
    /// the next pass of the real cycle applies the ordinary request rules, so a task may be sent to the RCS.
    /// </summary>
    public async Task AcceptRequestAgainAsync(ActorInfo actor, string station, CancellationToken ct = default)
    {
        if (!actor.IsAdmin) throw AppException.Forbidden("RCS_DIAG_ADMIN_ONLY", "RCS plans are for Administrators only.");
        var id = (station ?? "").Trim().ToUpperInvariant();
        var value = await uow.ExecuteAsync(async t =>
        {
            var row = await repo.GetSignalAsync(id, PlcSignalNames.MissionRequest, t)
                      ?? throw AppException.NotFound("PLC_SIGNAL_NOT_SEEN", $"WCS has not read a PLC_MissionRequest of station {id} yet.");
            if (row.Value == 0) throw AppException.Rejected("PLC_SIGNAL_ZERO", $"PLC_MissionRequest of {id} is 0: there is no request to take.");
            if (row.OrderId is { } orderId && await routing.GetOrderAsync(orderId, t) is { IsTerminal: false } running)
                throw AppException.Conflict("PLC_SIGNAL_ORDER_RUNNING", $"The order {running.RequestKey} created by this request is not finished.");
            row.Offer(clock.UtcNow);
            return row.Value;
        }, ct);
        await audit.WriteAsync(new AuditRecord("PLC_REQUEST_ACCEPT_AGAIN", actor.Username, actor.Role.ToString(), "PlcStation", id, AuditResult.Success, $"PLC_MissionRequest = {value} offered again", IpAddress: actor.IpAddress), ct);
    }

    public async Task<RcsPlanView> SaveAsync(ActorInfo actor, string processCode, bool enabled, RcsPlanDefinition input, CancellationToken ct = default)
    {
        if (!actor.IsAdmin) throw AppException.Forbidden("RCS_DIAG_ADMIN_ONLY", "RCS plans are for Administrators only.");
        var code = (processCode ?? "").Trim().ToUpperInvariant();
        static AppException Bad(string m) => AppException.Validation("RCS_PLAN_INVALID", m);
        // CR-095: the reason a save is refused has its own code, so the screen can say it
        static AppException Refused(string code, string m) => AppException.Validation(code, m);
        static bool PositionType(string v) => v.Length == 2 && int.TryParse(v, out var n) && n is >= 0 and <= 13;
        static RcsPlanPhase Clean(RcsPlanPhase? p, string name, bool positionsOptional)
        {
            if (p is null) throw Bad($"The {name} part is missing.");
            var x = new RcsPlanPhase(p.PositionCode?.Trim() ?? "", p.PositionType?.Trim() ?? "", p.ArriveMethod?.Trim() ?? "", p.ArrivePosition?.Trim() ?? "", p.TaskSeq?.Trim() ?? "", p.LeftMethod?.Trim() ?? "", p.LeftPosition?.Trim() ?? "");
            if (!positionsOptional)
            {
                if (x.PositionCode.Length is 0 or > 16) throw Bad($"{name}: positionCode is 1-16 characters.");
                if (!PositionType(x.PositionType)) throw Bad($"{name}: the position type is \"00\"-\"13\".");
                if (new[] { x.ArrivePosition, x.LeftPosition }.Any(v => v.Length is 0 or > 64)) throw Bad($"{name}: both callbacks need a position.");
            }
            if (new[] { x.ArriveMethod, x.LeftMethod }.Any(v => v.Length is 0 or > 64)) throw Bad($"{name}: both callbacks need a method.");
            if (x.TaskSeq.Length is 0 or > 32) throw Bad($"{name}: taskSeq is 1-32 characters.");
            return x;
        }
        if (input is null) throw Bad("The plan is missing.");
        var common = code == RcsPlanDefinition.CommonCode;
        var inherits = input.UseCommon && !common;   // CR-088
        var taskTyp = input.TaskTyp?.Trim() ?? "";
        if (taskTyp.Length > 16 || taskTyp.Length == 0 && !inherits) throw Refused("RCS_PLAN_TASKTYP", "taskTyp is 1-16 characters.");
        var locations = new Dictionary<string, RcsPlanLocation>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, l) in input.Locations ?? [])
        {
            var name = (key ?? "").Trim().ToUpperInvariant();
            var clean = new RcsPlanLocation(l?.PositionCode?.Trim() ?? "", l?.PositionType?.Trim() ?? "", l?.WaitPosition?.Trim() ?? "");
            if (name.Length == 0 || !locations.TryAdd(name, clean)) throw Bad($"Location '{key}' is empty or repeated.");
            if (clean.PositionCode.Length is 0 or > 16 || clean.WaitPosition.Length is 0 or > 64 || !PositionType(clean.PositionType)) throw Bad($"{name}: it needs a positionCode (1-16), a type \"00\"-\"13\" and a waiting position.");
        }
        // with a location table the positions of the two parts are only fallbacks and may stay empty
        var pick = inherits ? NoPhase : Clean(input.Pick, "Pick", common || locations.Count > 0); var drop = inherits ? NoPhase : Clean(input.Drop, "Drop", common || locations.Count > 0);
        var real = new[] { RealPlcModes.Off, RealPlcModes.Shadow, RealPlcModes.Live }.FirstOrDefault(m => m.Equals(input.RealPlc?.Trim() ?? RealPlcModes.Off, StringComparison.OrdinalIgnoreCase)) ?? throw Bad("The physical PLC mode is Off, Shadow or Live.");
        var numbers = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, n) in input.AmrNumbers ?? [])
        {
            if (string.IsNullOrWhiteSpace(key) || n is < 1 or > MaxAmrNumber || !numbers.TryAdd(key.Trim(), n)) throw Bad("An AMR entry is a robot code with a number from 1 to 9.");
        }
        var plan = input with { TaskTyp = taskTyp, Pick = pick, Drop = drop, Locations = locations.Count == 0 ? null : locations, RealPlc = real, AmrNumbers = numbers.Count == 0 ? null : numbers };
        if (!inherits && plan.Pick.TaskSeq == plan.Drop.TaskSeq) throw Bad("The pick and the drop continue different sub tasks.");
        var agvCode = common ? null : input.AgvCode?.Trim();   // CR-092: per process only
        if (agvCode is { Length: > 5 }) throw Refused("RCS_PLAN_AGV_CODE", "The AMR code is at most 5 characters (agvCode).");
        plan = plan with { UseCommon = inherits, AgvCode = string.IsNullOrEmpty(agvCode) ? null : agvCode };
        if (common) { enabled = false; plan = plan with { RealPlc = RealPlcModes.Off }; }   // the common configuration is not a process: it runs nothing by itself

        var saved = await uow.ExecuteAsync(async t =>
        {
            // CR-088: nothing of a configuration changes under a running order that uses it
            foreach (var s in await repo.OpenStatesAsync(t))
                if (await routing.GetOrderAsync(s.OrderId, t) is { IsTerminal: false } o
                    && (o.ProcessCode == code && await repo.GetAsync(code, t) is not null || common && await repo.GetAsync(o.ProcessCode, t) is { } used_ && Read(used_).UseCommon))
                    throw AppException.Conflict("RCS_PLAN_IN_USE", $"Order {o.RequestKey} of {o.ProcessCode} is running; the plan is changed after it ended.");
            var process = common ? null : await routing.GetProcessByCodeAsync(code, t) ?? throw AppException.NotFound("PROCESS_NOT_FOUND", $"Process {code} not found.");
            if (enabled && process is not null)
            {   // CR-086: one movement; every location it can start from or end at has an RCS position (the single fixed route of CR-083 needs no table)
                var version = await routing.GetPublishedVersionAsync(process.Id, t) ?? throw Refused("RCS_PLAN_NOT_PUBLISHED", $"Process {code} has no published version.");
                var full = await routing.GetVersionAsync(version.Id, t);
                var moves = full!.Steps.Where(s => s.Type != RouteStepType.ProcessCompletion).ToList();
                if (moves.Count != 1) throw Refused("RCS_PLAN_MOVEMENTS", $"Process {code} must have exactly one movement.");
                var used = process.TriggerLocationCodes.Concat(moves[0].Candidates.Select(c => c.LocationCode)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                if (inherits)
                {
                    if (await repo.GetAsync(RcsPlanDefinition.CommonCode, t) is null) throw Refused("RCS_PLAN_COMMON_MISSING", "Save the common configuration first.");
                }
                else if (plan.Locations is null)
                {
                    if (process.TriggerLocationCodes.Count != 1 || moves[0].SourceMode != SourceMode.Request || moves[0].DestinationMode != DestinationMode.Candidates || moves[0].Candidates.Count(c => c.Role == CandidateRole.Destination) != 1)
                        throw Refused("RCS_PLAN_POSITIONS_MISSING", $"Process {code} has more than one route: list the RCS position of every location ({string.Join(", ", used)}).");
                }
                else if (used.Where(c => plan.Location(c) is null).ToList() is { Count: > 0 } missing)
                    throw Refused("RCS_PLAN_POSITIONS_MISSING", $"No RCS position for: {string.Join(", ", missing)}.");
            }
            var row = await repo.GetAsync(code, t);
            if (row is null) { row = new ProcessRcsPlan(code); repo.Add(row); }
            row.Save(enabled, JsonSerializer.Serialize(plan, Json), actor.Username, clock.UtcNow);
            return row;
        }, ct);
        await audit.WriteAsync(new AuditRecord("RCS_PLAN_SAVE", actor.Username, actor.Role.ToString(), "RcsPlan", code, AuditResult.Success,
            $"enabled {enabled}; taskTyp {plan.TaskTyp}; {plan.Pick.PositionCode} (seq {plan.Pick.TaskSeq}) -> {plan.Drop.PositionCode} (seq {plan.Drop.TaskSeq}); simulated PLC in Real {plan.AllowSimulatedPlcInReal}; AMR {plan.AgvCode ?? "chosen by the RCS"}", IpAddress: actor.IpAddress), ct);
        return new RcsPlanView(saved.ProcessCode, saved.Enabled, plan, saved.UpdatedAt, saved.UpdatedBy);
    }
}

/// <summary>CR-083: sends the continueTask of one sub task (taskSeq), once, through the continue outbox.</summary>
public interface IRcsSequenceContinue
{
    Task<RcsCallResult> ContinueSequenceAsync(string requestCode, string taskSeq, string stationCode, CancellationToken ct = default);
}

public sealed record LegPlanStateView(string Phase, string Stage, string Station, DateTimeOffset? ArrivedAt, string? ArrivedBy, DateTimeOffset? PermittedAt, string? PermittedBy, DateTimeOffset? LeftAt, string? LeftBy,
    DateTimeOffset? CompletedAt, string? Note, string TaskSeq, string? ContinueState, Guid? ContinueId, string? ContinueMessage, string? ContinueBlocked, int? WaitSeconds = null, bool Overdue = false);
public sealed record LegPlanView(Guid LegId, Guid OrderId, string ProcessCode, string TaskTyp, string RequestCode, string? RcsTaskId, IReadOnlyList<LegPlanStateView> Phases);
