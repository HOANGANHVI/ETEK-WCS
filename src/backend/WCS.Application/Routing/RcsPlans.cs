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
/// <param name="SendAgvCode">Send the AMR code of the WCS AGV (Legacy dispatch). false = the RCS chooses the AMR.</param>
public sealed record RcsPlanDefinition(string TaskTyp, RcsPlanPhase Pick, RcsPlanPhase Drop, bool SkipReceiveRequest = false, bool AllowSimulatedPlcInReal = true, bool SendAgvCode = false,
    Dictionary<string, RcsPlanLocation>? Locations = null, string RealPlc = RealPlcModes.Off, Dictionary<string, int>? AmrNumbers = null)
{
    public RcsPlanLocation? Location(string code) => Locations?.FirstOrDefault(x => string.Equals(x.Key, code, StringComparison.OrdinalIgnoreCase)).Value;

    /// <summary>The pick or drop part at one location: the methods and the sub task of the phase, the positions of the location when the plan lists it.</summary>
    public RcsPlanPhase At(LegPhase phase, string code)
    {
        var part = phase == LegPhase.Pick ? Pick : Drop;
        return Location(code) is { } l ? part with { PositionCode = l.PositionCode, PositionType = l.PositionType, ArrivePosition = l.WaitPosition, LeftPosition = l.WaitPosition } : part;
    }
}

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
        var taskTyp = input.TaskTyp?.Trim() ?? "";
        if (taskTyp.Length is 0 or > 16) throw Bad("taskTyp is 1-16 characters.");
        var locations = new Dictionary<string, RcsPlanLocation>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, l) in input.Locations ?? [])
        {
            var name = (key ?? "").Trim().ToUpperInvariant();
            var clean = new RcsPlanLocation(l?.PositionCode?.Trim() ?? "", l?.PositionType?.Trim() ?? "", l?.WaitPosition?.Trim() ?? "");
            if (name.Length == 0 || !locations.TryAdd(name, clean)) throw Bad($"Location '{key}' is empty or repeated.");
            if (clean.PositionCode.Length is 0 or > 16 || clean.WaitPosition.Length is 0 or > 64 || !PositionType(clean.PositionType)) throw Bad($"{name}: it needs a positionCode (1-16), a type \"00\"-\"13\" and a waiting position.");
        }
        // with a location table the positions of the two parts are only fallbacks and may stay empty
        var pick = Clean(input.Pick, "Pick", locations.Count > 0); var drop = Clean(input.Drop, "Drop", locations.Count > 0);
        var real = new[] { RealPlcModes.Off, RealPlcModes.Shadow, RealPlcModes.Live }.FirstOrDefault(m => m.Equals(input.RealPlc?.Trim() ?? RealPlcModes.Off, StringComparison.OrdinalIgnoreCase)) ?? throw Bad("The physical PLC mode is Off, Shadow or Live.");
        var numbers = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, n) in input.AmrNumbers ?? [])
        {
            if (string.IsNullOrWhiteSpace(key) || n is < 1 or > 3 || !numbers.TryAdd(key.Trim(), n)) throw Bad("An AMR entry is a robot code with the number 1, 2 or 3.");
        }
        var plan = input with { TaskTyp = taskTyp, Pick = pick, Drop = drop, Locations = locations.Count == 0 ? null : locations, RealPlc = real, AmrNumbers = numbers.Count == 0 ? null : numbers };
        if (plan.Pick.TaskSeq == plan.Drop.TaskSeq) throw Bad("The pick and the drop continue different sub tasks.");

        var saved = await uow.ExecuteAsync(async t =>
        {
            var process = await routing.GetProcessByCodeAsync(code, t) ?? throw AppException.NotFound("PROCESS_NOT_FOUND", $"Process {code} not found.");
            if (enabled)
            {   // CR-086: one movement; every location it can start from or end at has an RCS position (the single fixed route of CR-083 needs no table)
                var version = await routing.GetPublishedVersionAsync(process.Id, t) ?? throw Bad($"Process {code} has no published version.");
                var full = await routing.GetVersionAsync(version.Id, t);
                var moves = full!.Steps.Where(s => s.Type != RouteStepType.ProcessCompletion).ToList();
                if (moves.Count != 1) throw Bad($"Process {code} must have exactly one movement.");
                var used = process.TriggerLocationCodes.Concat(moves[0].Candidates.Select(c => c.LocationCode)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                if (plan.Locations is null)
                {
                    if (process.TriggerLocationCodes.Count != 1 || moves[0].SourceMode != SourceMode.Request || moves[0].DestinationMode != DestinationMode.Candidates || moves[0].Candidates.Count(c => c.Role == CandidateRole.Destination) != 1)
                        throw Bad($"Process {code} has more than one route: list the RCS position of every location ({string.Join(", ", used)}).");
                }
                else if (used.Where(c => plan.Location(c) is null).ToList() is { Count: > 0 } missing)
                    throw Bad($"No RCS position for: {string.Join(", ", missing)}.");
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
