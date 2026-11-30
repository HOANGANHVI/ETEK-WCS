using System.Text.Json;
using Microsoft.Extensions.Logging;
using WCS.Application.Abstractions;
using WCS.Application.Auth;
using WCS.Application.Common;
using WCS.Application.RcsDiagnostics;
using WCS.Domain.Rcs;
using WCS.Domain.RcsDiagnostics;
using WCS.Domain.Users;

namespace WCS.Application.RcsTrips;

public sealed record TripPoint(string PositionCode, string Type);
public sealed record TripStepDefinition(string Label, string TaskSeq, string? WaitPosition, List<string> Checks);
public sealed record TripTemplateInput(string Name, string TaskTyp, string? AgvCode, List<TripPoint> Path, List<TripStepDefinition> Steps);
public sealed record TripTemplateView(Guid Id, string Name, string TaskTyp, string? AgvCode, IReadOnlyList<TripPoint> Path, IReadOnlyList<TripStepDefinition> Steps, DateTimeOffset UpdatedAt, string UpdatedBy);

public sealed record TripCallbackView(DateTimeOffset At, string? Method, string? Position, string? RobotCode, string? ReqCode, string State, int Repeats, string? Body);
public sealed record TripExchangeView(DateTimeOffset At, string Api, string ReqCode, string Outcome, string? RcsCode, string? RcsMessage, string? Request, string? Response, string By);
public sealed record TripStepView(Guid Id, int Order, string Label, string TaskSeq, string? WaitPosition, IReadOnlyList<string> Checks, string ReqCode, string State, bool CallbackAtPosition, bool CallbackSeenAtApproval,
    string? ApprovedBy, DateTimeOffset? ApprovedAt, int Attempts, string? ResponseCode, string? ResponseMessage, string? ResolvedBy, string? ResolutionNote);
/// <param name="NextStepId">The only step that may be approved now; null = none.</param>
public sealed record TripView(Guid Id, string TemplateName, string TaskTyp, string? AgvCode, IReadOnlyList<TripPoint> Path, string State, string CreateReqCode, string? RcsTaskId, string? LastMessage, string? LastRcsStatus,
    DateTimeOffset? StatusCheckedAt, string Reason, string? Result, string? CloseNote, string? ClosedBy, DateTimeOffset? ClosedAt, string CreatedBy, DateTimeOffset CreatedAt,
    Guid? NextStepId, IReadOnlyList<TripStepView> Steps, IReadOnlyList<TripCallbackView> Callbacks, IReadOnlyList<TripExchangeView> Exchanges);
public sealed record TripSummary(Guid Id, string TemplateName, string State, string? Result, string? RcsTaskId, string CreatedBy, DateTimeOffset CreatedAt);

public interface IRcsTripRepository
{
    Task<IReadOnlyList<RcsTripTemplate>> ListTemplatesAsync(CancellationToken ct = default);
    Task<RcsTripTemplate?> GetTemplateAsync(Guid id, CancellationToken ct = default);
    Task<RcsTripTemplate?> GetTemplateByNameAsync(string name, CancellationToken ct = default);
    void Add(RcsTripTemplate template);
    void Remove(RcsTripTemplate template);
    Task<IReadOnlyList<RcsTrip>> ListTripsAsync(int take, CancellationToken ct = default);
    Task<RcsTrip?> GetTripAsync(Guid id, CancellationToken ct = default);
    Task<RcsTrip?> GetOpenTripAsync(CancellationToken ct = default);
    Task<IReadOnlyList<RcsTripStep>> ListStepsAsync(Guid tripId, CancellationToken ct = default);
    void Add(RcsTrip trip);
    void Add(RcsTripStep step);
    /// <summary>The unfinished tasks and orders of the Real operating mode.</summary>
    Task<int> CountRealWorkAsync(CancellationToken ct = default);
    Task<bool> OwnsTaskCodeAsync(string taskCode, CancellationToken ct = default);
    Task<IReadOnlyList<RcsCallbackLogEntry>> CallbacksAsync(string taskCode, CancellationToken ct = default);
    /// <summary>The recorded requests whose reqCode starts with the prefix of the trip.</summary>
    Task<IReadOnlyList<RcsApiTest>> ExchangesAsync(string reqCodePrefix, CancellationToken ct = default);
}

/// <summary>
/// CR-082: a hand-driven test trip against the RCS saved in the UI. WCS creates the task and sends one continueTask for each point ONLY when an Admin approves it. It sends nothing by itself, never repeats a
/// request on its own, and touches no inventory, rack, reservation, AGV or PLC. Requests go through the RCS diagnostics module (history, masking, audit); a callback only informs the screen.
/// WCS does NOT check any station interlock: the checks of a step are what the Admin declares to have verified on site.
/// </summary>
public sealed class RcsTripService(IUnitOfWork uow, IRcsTripRepository repo, RcsDiagnosticsService diagnostics, IClock clock, IAuditLog audit, ILogger<RcsTripService> logger)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    /// <summary>A request still "sending" after this long was interrupted (restart): its result is unknown.</summary>
    private static readonly TimeSpan Lost = TimeSpan.FromSeconds(90);

    private static T Read<T>(string json) where T : new() => JsonSerializer.Deserialize<T>(json, Json) ?? new T();
    private static AppException Bad(string message) => AppException.Validation("TRIP_INVALID", message);
    private static string Required(string? text, string what) => string.IsNullOrWhiteSpace(text) ? throw AppException.Validation("REASON_REQUIRED", $"{what} is required.") : text.Trim().Length > 500 ? throw Bad($"{what} is at most 500 characters.") : text.Trim();

    private static void RequireAdmin(ActorInfo actor)
    {
        if (!actor.IsAdmin) throw AppException.Forbidden("RCS_DIAG_ADMIN_ONLY", "RCS test trips are for Administrators only.");
    }

    // ================================================================================ templates
    public async Task<IReadOnlyList<TripTemplateView>> TemplatesAsync(ActorInfo actor, CancellationToken ct = default)
    {
        RequireAdmin(actor);
        return (await repo.ListTemplatesAsync(ct)).Select(View).ToList();
    }

    private static TripTemplateView View(RcsTripTemplate t) => new(t.Id, t.Name, t.TaskTyp, t.AgvCode, Read<List<TripPoint>>(t.PathJson), Read<List<TripStepDefinition>>(t.StepsJson), t.UpdatedAt, t.UpdatedBy);

    public async Task<TripTemplateView> SaveTemplateAsync(ActorInfo actor, TripTemplateInput input, CancellationToken ct = default)
    {
        RequireAdmin(actor);
        var name = input.Name?.Trim() ?? ""; var taskTyp = input.TaskTyp?.Trim() ?? ""; var agv = string.IsNullOrWhiteSpace(input.AgvCode) ? null : input.AgvCode.Trim();
        if (name.Length is 0 or > 80) throw Bad("The name is 1-80 characters.");
        if (taskTyp.Length is 0 or > 16) throw Bad("taskTyp is 1-16 characters.");
        if (agv is { Length: > 5 }) throw Bad("The AMR code (agvCode) is at most 5 characters.");
        var path = (input.Path ?? []).Select(p => new TripPoint(p.PositionCode?.Trim() ?? "", p.Type?.Trim() ?? "")).ToList();
        if (path.Count is < 2 or > 50) throw Bad("The path has 2-50 points.");
        if (path.Any(p => p.PositionCode.Length is 0 or > 64)) throw Bad("Every point of the path needs a positionCode.");
        if (path.Any(p => !(p.Type.Length == 2 && int.TryParse(p.Type, out var n) && n is >= 0 and <= 13))) throw Bad("The position type is \"00\"-\"13\" (API document 5.2.1).");
        var steps = (input.Steps ?? []).Select(s => new TripStepDefinition(s.Label?.Trim() ?? "", s.TaskSeq?.Trim() ?? "", string.IsNullOrWhiteSpace(s.WaitPosition) ? null : s.WaitPosition.Trim(),
            (s.Checks ?? []).Select(c => c?.Trim() ?? "").Where(c => c.Length > 0).ToList())).ToList();
        if (steps.Count is 0 or > 20) throw Bad("A trip has 1-20 continueTask steps.");
        if (steps.Any(s => s.Label.Length is 0 or > 120)) throw Bad("Every step needs a name of at most 120 characters.");
        if (steps.Any(s => s.TaskSeq.Length is 0 or > 32)) throw Bad("Every step needs a taskSeq of at most 32 characters.");
        if (steps.Select(s => s.TaskSeq).Distinct(StringComparer.Ordinal).Count() != steps.Count) throw Bad("Each taskSeq is used once.");
        if (steps.Any(s => s.Checks.Count is 0 or > 20 || s.Checks.Any(c => c.Length > 200))) throw Bad("Every step needs 1-20 things to check (at most 200 characters each).");

        var saved = await uow.ExecuteAsync(async t =>
        {
            var row = await repo.GetTemplateByNameAsync(name, t);
            if (row is null) { row = new RcsTripTemplate(name); repo.Add(row); }
            row.Save(taskTyp, agv, JsonSerializer.Serialize(path, Json), JsonSerializer.Serialize(steps, Json), actor.Username, clock.UtcNow);
            return row;
        }, ct);
        await Audit(actor, "RCS_TRIP_TEMPLATE_SAVE", name, $"taskTyp {taskTyp}; path {string.Join(" -> ", path.Select(p => p.PositionCode))}; steps {string.Join(", ", steps.Select(s => s.TaskSeq))}", ct);
        return View(saved);
    }

    public async Task DeleteTemplateAsync(ActorInfo actor, Guid id, CancellationToken ct = default)
    {
        RequireAdmin(actor);
        var name = await uow.ExecuteAsync(async t =>
        {
            var row = await repo.GetTemplateAsync(id, t) ?? throw AppException.NotFound("TRIP_TEMPLATE_NOT_FOUND", "Trip template not found.");
            repo.Remove(row);
            return row.Name;
        }, ct);
        await Audit(actor, "RCS_TRIP_TEMPLATE_DELETE", name, "deleted (past trips keep their own copy)", ct);
    }

    // ================================================================================ trips
    public async Task<IReadOnlyList<TripSummary>> TripsAsync(ActorInfo actor, CancellationToken ct = default)
    {
        RequireAdmin(actor);
        return (await repo.ListTripsAsync(50, ct)).Select(x => new TripSummary(x.Id, x.TemplateName, x.State.ToString(), x.Result?.ToString(), x.RcsTaskId, x.CreatedBy, x.CreatedAt)).ToList();
    }

    public async Task<TripView> StartAsync(ActorInfo actor, Guid templateId, bool confirmRealRcs, string? reason, CancellationToken ct = default)
    {
        RequireAdmin(actor);
        var why = Required(reason, "A reason");
        if (!confirmRealRcs) throw AppException.Rejected("TRIP_REAL_NOT_CONFIRMED", "Confirm that the request is sent to the REAL RCS and that an AMR will move.");
        var id = Guid.NewGuid();
        await uow.ExecuteAsync(async t =>
        {
            var template = await repo.GetTemplateAsync(templateId, t) ?? throw AppException.NotFound("TRIP_TEMPLATE_NOT_FOUND", "Trip template not found.");
            if (await repo.GetOpenTripAsync(t) is { } open) throw AppException.Conflict("TRIP_ALREADY_OPEN", $"The trip of {open.CreatedAt:HH:mm} is not closed; only one trip can be open.");
            if (await repo.CountRealWorkAsync(t) is > 0 and var work) throw AppException.Rejected("TRIP_REAL_WORK_ACTIVE", $"{work} unfinished Real task(s) / order(s) exist; finish them before a test trip.");
            var key = "T" + id.ToString("N")[..22];   // every reqCode of the trip starts with this (at most 32 characters in all)
            repo.Add(RcsTrip.Create(id, template.Name, template.TaskTyp, template.AgvCode, template.PathJson, key + "-C", why, actor.Username, clock.UtcNow));
            var steps = Read<List<TripStepDefinition>>(template.StepsJson);
            for (var i = 0; i < steps.Count; i++)
                repo.Add(new RcsTripStep(id, i + 1, steps[i].Label, steps[i].TaskSeq, steps[i].WaitPosition, JsonSerializer.Serialize(steps[i].Checks, Json), $"{key}-S{i + 1}"));
            return 0;
        }, ct);
        await Audit(actor, "RCS_TRIP_START", id.ToString(), $"template {templateId}; reason: {why}", ct);
        await SendCreateAsync(actor, id);
        return await GetAsync(actor, id, ct);
    }

    /// <summary>The same create request (same reqCode) once more, after a result that is not known or a refusal.</summary>
    public async Task<TripView> ResendCreateAsync(ActorInfo actor, Guid id, string? reason, CancellationToken ct = default)
    {
        RequireAdmin(actor);
        var why = Required(reason, "A reason");
        await uow.ExecuteAsync(async t =>
        {
            var trip = await TripAsync(id, t);
            Expire(trip);
            if (trip.State is not (RcsTripState.CreateUnknown or RcsTripState.CreateRejected)) throw AppException.Rejected("TRIP_NOT_WAITING", $"The trip is {trip.State}; the create request is not sent again.");
            trip.Sending(clock.UtcNow);
            return 0;
        }, ct);
        await Audit(actor, "RCS_TRIP_CREATE_RESEND", id.ToString(), why, ct);
        await SendCreateAsync(actor, id);
        return await GetAsync(actor, id, ct);
    }

    private async Task SendCreateAsync(ActorInfo actor, Guid id)
    {
        var trip = await uow.ExecuteAsync(t => TripAsync(id, t), CancellationToken.None);
        var body = new Dictionary<string, object?>
        {
            ["reqCode"] = trip.CreateReqCode, ["taskTyp"] = trip.TaskTyp,
            ["positionCodePath"] = Read<List<TripPoint>>(trip.PathJson).Select(p => new { positionCode = p.PositionCode, type = p.Type }).ToList(),
        };
        if (trip.AgvCode is not null) body["agvCode"] = trip.AgvCode;
        var (state, code, message, data) = await SendAsync(actor, "genAgvSchedulingTask", body);
        var next = state switch
        {
            RcsTripStepState.Accepted when data is not null => RcsTripState.Running,
            RcsTripStepState.Rejected => RcsTripState.CreateRejected,
            _ => RcsTripState.CreateUnknown,
        };
        if (state == RcsTripStepState.Accepted && data is null) message = "The RCS accepted the request but returned no task id; read it on the RCS and enter it here";
        await uow.ExecuteAsync(async t =>
        {
            (await TripAsync(id, t)).CreateAnswered(next, next == RcsTripState.Running ? data : null, message ?? (code is null ? null : "RCS code " + code), clock.UtcNow);
            return 0;
        }, CancellationToken.None);
    }

    public async Task<TripView> AdoptTaskIdAsync(ActorInfo actor, Guid id, string? taskId, string? reason, CancellationToken ct = default)
    {
        RequireAdmin(actor);
        var why = Required(reason, "A reason");
        var value = taskId?.Trim() ?? "";
        if (value.Length is 0 or > 64) throw Bad("The task id is 1-64 characters.");
        await uow.ExecuteAsync(async t =>
        {
            var trip = await TripAsync(id, t);
            Expire(trip);
            if (trip.State != RcsTripState.CreateUnknown) throw AppException.Rejected("TRIP_NOT_WAITING", $"The trip is {trip.State}; a task id is entered only when the result of the create request is unknown.");
            trip.AdoptTaskId(value, clock.UtcNow);
            return 0;
        }, ct);
        await Audit(actor, "RCS_TRIP_TASK_ID", id.ToString(), $"task id {value}; {why}", ct);
        return await GetAsync(actor, id, ct);
    }

    /// <summary>Approves and sends ONE continueTask: only the next step, only with every check ticked. Without a callback from the wait position the Admin has to accept that separately.</summary>
    public async Task<TripView> ApproveAsync(ActorInfo actor, Guid id, Guid stepId, IReadOnlyCollection<int>? tickedChecks, bool acceptNoCallback, CancellationToken ct = default)
    {
        RequireAdmin(actor);
        try
        {
            await uow.ExecuteAsync(async t =>
            {
                var trip = await TripAsync(id, t);
                if (trip.State != RcsTripState.Running) throw AppException.Rejected("TRIP_NOT_RUNNING", $"The trip is {trip.State}; nothing can be approved.");
                var steps = await repo.ListStepsAsync(id, t);
                var step = steps.FirstOrDefault(s => s.Id == stepId) ?? throw AppException.NotFound("TRIP_STEP_NOT_FOUND", "Step not found.");
                var next = steps.OrderBy(s => s.Order).FirstOrDefault(s => !s.IsDone);
                if (next?.Id != step.Id || step.State != RcsTripStepState.Waiting) throw AppException.Rejected("TRIP_STEP_NOT_NEXT", "Only the next step that was not sent yet can be approved.");
                var checks = Read<List<string>>(step.ChecksJson);
                if (tickedChecks is null || Enumerable.Range(0, checks.Count).Any(i => !tickedChecks.Contains(i))) throw AppException.Rejected("TRIP_CHECKS_INCOMPLETE", "Every check of the step has to be confirmed.");
                var seen = CallbackAt(step, steps, trip, await repo.CallbacksAsync(trip.RcsTaskId!, t));
                if (!seen && !acceptNoCallback) throw AppException.Rejected("TRIP_NO_CALLBACK", "No callback from the wait position has arrived; confirm separately that the AMR is there.");
                step.Approve(actor.Username, seen, clock.UtcNow);
                return 0;
            }, ct);
        }
        catch (AppException ex)
        {
            logger.LogWarning("RCS trip approval of step {StepId} refused: {Reason}; ticked {Ticked}; accepted without callback {NoCallback}. {EventCode}", stepId, ex.Code + " " + ex.Message, string.Join(",", tickedChecks ?? []), acceptNoCallback, "RCS_TRIP_APPROVAL_REFUSED");
            throw;
        }
        await SendContinueAsync(actor, id, stepId, "approved");
        return await GetAsync(actor, id, ct);
    }

    /// <summary>The same continueTask (same reqCode) once more, after a refusal or an unknown result.</summary>
    public async Task<TripView> ResendStepAsync(ActorInfo actor, Guid id, Guid stepId, string? reason, CancellationToken ct = default)
    {
        RequireAdmin(actor);
        var why = Required(reason, "A reason");
        await uow.ExecuteAsync(async t =>
        {
            var trip = await TripAsync(id, t);
            if (trip.State != RcsTripState.Running) throw AppException.Rejected("TRIP_NOT_RUNNING", $"The trip is {trip.State}; nothing can be sent.");
            var step = await StepAsync(id, stepId, t);
            Expire(step);
            if (!step.IsHeld) throw AppException.Rejected("TRIP_STEP_NOT_HELD", $"The step is {step.State}; only a refused or unknown one can be sent again.");
            step.ResolvedForResend(actor.Username, why);
            step.MarkSending(clock.UtcNow);
            return 0;
        }, ct);
        await SendContinueAsync(actor, id, stepId, "resent: " + why);
        return await GetAsync(actor, id, ct);
    }

    /// <summary>The Admin saw on the RCS / on site that the sub task ran. Nothing is sent.</summary>
    public async Task<TripView> ConfirmStepAsync(ActorInfo actor, Guid id, Guid stepId, string? reason, CancellationToken ct = default)
    {
        RequireAdmin(actor);
        var why = Required(reason, "A reason");
        await uow.ExecuteAsync(async t =>
        {
            if (!(await TripAsync(id, t)).IsOpen) throw AppException.Rejected("TRIP_NOT_RUNNING", "The trip is closed.");
            var step = await StepAsync(id, stepId, t);
            Expire(step);
            if (!step.IsHeld) throw AppException.Rejected("TRIP_STEP_NOT_HELD", $"The step is {step.State}; only a refused or unknown one can be confirmed.");
            step.Confirm(actor.Username, why);
            return 0;
        }, ct);
        await Audit(actor, "RCS_TRIP_STEP_CONFIRMED", id.ToString(), $"step {stepId}; {why}", ct);
        return await GetAsync(actor, id, ct);
    }

    private async Task SendContinueAsync(ActorInfo actor, Guid id, Guid stepId, string how)
    {
        var (trip, step) = await uow.ExecuteAsync(async t => (await TripAsync(id, t), await StepAsync(id, stepId, t)), CancellationToken.None);
        await Audit(actor, "RCS_TRIP_CONTINUE", id.ToString(), $"step {step.Order} taskSeq {step.TaskSeq}; {how}; callback at position seen: {step.CallbackSeen}", CancellationToken.None);
        var body = new Dictionary<string, object?> { ["reqCode"] = step.ReqCode, ["taskCode"] = trip.RcsTaskId, ["taskSeq"] = step.TaskSeq };
        var (state, code, message, _) = await SendAsync(actor, "continueTask", body);
        await uow.ExecuteAsync(async t => { (await StepAsync(id, stepId, t)).Answered(state, code, message); return 0; }, CancellationToken.None);
    }

    public async Task<TripView> QueryStatusAsync(ActorInfo actor, Guid id, CancellationToken ct = default)
    {
        RequireAdmin(actor);
        var trip = await uow.ExecuteAsync(t => TripAsync(id, t), ct);
        if (trip.RcsTaskId is not { } taskId) throw AppException.Rejected("TRIP_NO_TASK_ID", "The RCS task id is not known.");
        var run = await diagnostics.ExecuteAsync(actor, "queryTaskStatus", JsonSerializer.SerializeToElement(new Dictionary<string, object?> { ["reqCode"] = $"{trip.CreateReqCode[..^1]}Q{clock.UtcNow:HHmmss}", ["taskCodes"] = new[] { taskId } }, Json), ct);
        var status = run.Success ? StatusOf(run.ResponseBody, taskId) ?? "NOT_LISTED" : run.Outcome;
        await uow.ExecuteAsync(async t => { (await TripAsync(id, t)).Observed(status, clock.UtcNow); return 0; }, ct);
        return await GetAsync(actor, id, ct);
    }

    /// <summary>cancelTask with forceCancel "0": the AMR puts the rack down where it is. The trip stays open until an Admin closes it.</summary>
    public async Task<TripView> CancelTaskAsync(ActorInfo actor, Guid id, string? reason, CancellationToken ct = default)
    {
        RequireAdmin(actor);
        var why = Required(reason, "A reason");
        var trip = await uow.ExecuteAsync(t => TripAsync(id, t), ct);
        if (!trip.IsOpen || trip.RcsTaskId is not { } taskId) throw AppException.Rejected("TRIP_NO_TASK_ID", "There is no open RCS task to cancel.");
        await Audit(actor, "RCS_TRIP_CANCEL", id.ToString(), why, ct);
        var (state, code, message, _) = await SendAsync(actor, "cancelTask", new Dictionary<string, object?> { ["reqCode"] = trip.CreateReqCode[..^1] + "X", ["forceCancel"] = "0", ["taskCode"] = taskId });
        await uow.ExecuteAsync(async t => { (await TripAsync(id, t)).Note($"cancelTask: {state}{(code is null ? "" : " (code " + code + ")")} {message}", clock.UtcNow); return 0; }, CancellationToken.None);
        return await GetAsync(actor, id, ct);
    }

    /// <summary>The Admin ends the test and records the result. Nothing is sent; the RCS task is not touched.</summary>
    public async Task<TripView> CloseAsync(ActorInfo actor, Guid id, bool passed, string? note, CancellationToken ct = default)
    {
        RequireAdmin(actor);
        var why = Required(note, "A note");
        await uow.ExecuteAsync(async t =>
        {
            var trip = await TripAsync(id, t);
            if (!trip.IsOpen) return 0;
            if (passed && (await repo.ListStepsAsync(id, t)).Any(s => !s.IsDone)) throw AppException.Rejected("TRIP_STEPS_OPEN", "A trip passes only when every step was accepted or confirmed.");
            trip.Close(passed ? RcsTripResult.Passed : RcsTripResult.Failed, why, actor.Username, clock.UtcNow);
            return 0;
        }, ct);
        await Audit(actor, "RCS_TRIP_CLOSE", id.ToString(), $"{(passed ? "Passed" : "Failed")}: {why}", ct);
        return await GetAsync(actor, id, ct);
    }

    public async Task<TripView> GetAsync(ActorInfo actor, Guid id, CancellationToken ct = default)
    {
        RequireAdmin(actor);
        return await uow.ExecuteAsync(async t =>
        {
            var trip = await TripAsync(id, t);
            var steps = (await repo.ListStepsAsync(id, t)).OrderBy(s => s.Order).ToList();
            Expire(trip);
            foreach (var s in steps) Expire(s);
            var callbacks = trip.RcsTaskId is { } code ? await repo.CallbacksAsync(code, t) : [];
            var exchanges = await repo.ExchangesAsync(trip.CreateReqCode[..^1], t);   // "<key>-"
            var next = trip.State == RcsTripState.Running ? steps.FirstOrDefault(s => !s.IsDone) : null;
            return new TripView(trip.Id, trip.TemplateName, trip.TaskTyp, trip.AgvCode, Read<List<TripPoint>>(trip.PathJson), trip.State.ToString(), trip.CreateReqCode, trip.RcsTaskId, trip.LastMessage, trip.LastRcsStatus,
                trip.StatusCheckedAt, trip.Reason, trip.Result?.ToString(), trip.CloseNote, trip.ClosedBy, trip.ClosedAt, trip.CreatedBy, trip.CreatedAt,
                next is { State: RcsTripStepState.Waiting } ? next.Id : null,
                steps.Select(s => new TripStepView(s.Id, s.Order, s.Label, s.TaskSeq, s.WaitPosition, Read<List<string>>(s.ChecksJson), s.ReqCode, s.State.ToString(), CallbackAt(s, steps, trip, callbacks), s.CallbackSeen,
                    s.ApprovedBy, s.ApprovedAt, s.Attempts, s.ResponseCode, s.ResponseMessage, s.ResolvedBy, s.ResolutionNote)).ToList(),
                callbacks.Select(c => new TripCallbackView(c.ReceivedAt, c.Method, c.PositionCode, c.RobotCode, c.ReqCode, c.State.ToString(), c.DuplicateCount, c.RequestJson)).ToList(),
                exchanges.Select(x => new TripExchangeView(x.ExecutedAt, x.Api, x.RequestId, x.Outcome, x.RcsCode, x.RcsMessage, x.RequestJson, x.ResponseJson, x.Username)).ToList());
        }, ct);
    }

    // ------------------------------------------------------------------ helpers
    private async Task<RcsTrip> TripAsync(Guid id, CancellationToken t) => await repo.GetTripAsync(id, t) ?? throw AppException.NotFound("TRIP_NOT_FOUND", "Trip not found.");
    private async Task<RcsTripStep> StepAsync(Guid tripId, Guid stepId, CancellationToken t) =>
        (await repo.ListStepsAsync(tripId, t)).FirstOrDefault(s => s.Id == stepId) ?? throw AppException.NotFound("TRIP_STEP_NOT_FOUND", "Step not found.");

    private void Expire(RcsTrip trip)
    {
        if (trip.State == RcsTripState.Creating && clock.UtcNow - trip.SentAt > Lost) trip.CreateAnswered(RcsTripState.CreateUnknown, null, "WCS lost the request while it was being sent; the result is unknown", clock.UtcNow);
    }

    private void Expire(RcsTripStep step)
    {
        if (step.State == RcsTripStepState.Sending && step.SentAt is { } sent && clock.UtcNow - sent > Lost) step.Answered(RcsTripStepState.Unknown, null, "WCS lost the request while it was being sent; the result is unknown");
    }

    /// <summary>A callback of this task that names the wait position and arrived after the previous step was sent. No meaning is given to its method.</summary>
    private static bool CallbackAt(RcsTripStep step, IEnumerable<RcsTripStep> steps, RcsTrip trip, IReadOnlyList<RcsCallbackLogEntry> callbacks)
    {
        if (step.WaitPosition is not { } at) return false;
        var since = steps.Where(s => s.Order < step.Order && s.SentAt is not null).Select(s => s.SentAt!.Value).DefaultIfEmpty(trip.CreatedAt).Max();
        var until = step.ApprovedAt ?? DateTimeOffset.MaxValue;
        return callbacks.Any(c => c.State is not (RcsCallbackState.Invalid or RcsCallbackState.Conflict) && string.Equals(c.PositionCode, at, StringComparison.OrdinalIgnoreCase) && c.ReceivedAt >= since && c.ReceivedAt <= until);
    }

    /// <summary>One request through the diagnostics module. Accepted = code "0" only (CR-085); Rejected = code "1", or nothing could be sent; everything else (also "6") is Unknown.</summary>
    private async Task<(RcsTripStepState State, string? Code, string? Message, string? Data)> SendAsync(ActorInfo actor, string api, Dictionary<string, object?> body)
    {
        var reqCode = body.GetValueOrDefault("reqCode") as string;
        logger.LogInformation("RCS trip sends {Api} reqCode {ReqCode} by {User}. {EventCode}", api, reqCode, actor.Username, "RCS_TRIP_SEND");
        try
        {
            var run = await diagnostics.ExecuteAsync(actor, api, JsonSerializer.SerializeToElement(body, Json), CancellationToken.None);   // a closed browser must not cut a request in half
            var state = run.RcsCode is "0" && run.HttpStatus is >= 200 and < 300 ? RcsTripStepState.Accepted
                : run.RcsCode == "1" || run.Outcome == RcsOutcomes.NotConfigured ? RcsTripStepState.Rejected : RcsTripStepState.Unknown;
            logger.Log(state == RcsTripStepState.Accepted ? LogLevel.Information : LogLevel.Warning,
                "RCS trip {Api} reqCode {ReqCode} -> {State}; outcome {Outcome}; HTTP {HttpStatus}; RCS code {RcsCode}; {RcsMessage}; {Elapsed} ms; endpoint {Endpoint}. {EventCode}",
                api, reqCode, state, run.Outcome, run.HttpStatus, run.RcsCode, run.RcsMessage ?? run.ErrorMessage, run.DurationMs, run.Endpoint, "RCS_TRIP_ANSWER");
            return (state, run.RcsCode, run.RcsMessage ?? run.ErrorMessage, DataOf(run.ResponseBody));
        }
        catch (AppException ex)
        {   // refused before anything was sent (busy, validation)
            logger.LogWarning("RCS trip {Api} reqCode {ReqCode} was not sent: {Reason}. {EventCode}", api, reqCode, ex.Code + " " + ex.Message, "RCS_TRIP_NOT_SENT");
            return (RcsTripStepState.Rejected, ex.Code, ex.Message, null);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "RCS trip request {Api} failed with an unknown outcome. {EventCode}", api, "RCS_TRIP_SEND_FAILED");
            return (RcsTripStepState.Unknown, null, ex.GetType().Name, null);
        }
    }

    private static string? DataOf(string? body)
    {
        if (body is null) return null;
        try
        {
            using var doc = JsonDocument.Parse(body);
            var value = doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("data", out var d) && d.ValueKind == JsonValueKind.String ? d.GetString()?.Trim() : null;
            return value is { Length: > 0 and <= 64 } ? value : null;
        }
        catch (JsonException) { return null; }
    }

    private static string? StatusOf(string? body, string taskId)
    {
        if (body is null) return null;
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array) return null;
            foreach (var item in data.EnumerateArray())
                if (item.TryGetProperty("taskCode", out var c) && c.ToString() == taskId && item.TryGetProperty("taskStatus", out var s)) return s.ToString();
            return null;
        }
        catch (JsonException) { return null; }
    }

    private Task Audit(ActorInfo actor, string action, string target, string detail, CancellationToken ct)
    {
        logger.LogInformation("RCS trip action {Action} on {Target} by {User}: {Detail}. {EventCode}", action, target, actor.Username, detail, "RCS_TRIP_ACTION");
        return audit.WriteAsync(new AuditRecord(action, actor.Username, actor.Role.ToString(), "RcsTrip", target, AuditResult.Success, detail, IpAddress: actor.IpAddress), ct);
    }
}
