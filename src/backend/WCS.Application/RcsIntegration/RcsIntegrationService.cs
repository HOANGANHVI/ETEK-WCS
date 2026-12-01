using System.Text.Json;
using WCS.Application.Abstractions;
using WCS.Application.Common;
using WCS.Application.Routing;
using WCS.Domain.Common;
using WCS.Domain.Rcs;
using WCS.Domain.RcsDiagnostics;
using WCS.Domain.Routing;
using WCS.Domain.Tasks;

namespace WCS.Application.RcsIntegration;

public interface IRcsIntegrationRepository
{
    Task<RcsTaskSession?> GetSessionAsync(Guid id, CancellationToken ct = default);
    Task<RcsTaskSession?> GetSessionByRequestCodeAsync(string requestCode, CancellationToken ct = default);
    /// <summary>By the official RCS task id first, then by the taskCode WCS supplied.</summary>
    Task<RcsTaskSession?> FindSessionByTaskCodeAsync(string taskCode, CancellationToken ct = default);
    Task<(RcsSessionOwner Kind, Guid? Id)> FindOwnerAsync(string requestCode, CancellationToken ct = default);
    void Add(RcsTaskSession session);
    Task<IReadOnlyList<RcsTaskSession>> ListSessionsAsync(IReadOnlyCollection<RcsSessionState> states, DateTimeOffset? statusCheckedBefore, int take, CancellationToken ct = default);

    Task<RcsContinueRequest?> GetContinueAsync(string requestCode, string triggerKey, CancellationToken ct = default);
    Task<RcsContinueRequest?> GetContinueByIdAsync(Guid id, CancellationToken ct = default);
    Task<IReadOnlyList<RcsContinueRequest>> ListContinuesAsync(IReadOnlyCollection<RcsContinueState> states, int take, CancellationToken ct = default);
    void Add(RcsContinueRequest request);

    Task<RcsCallbackLogEntry?> GetCallbackAsync(Guid id, CancellationToken ct = default);
    Task<RcsCallbackLogEntry?> FindCallbackAsync(string reqCode, string taskCode, string bodyHash, CancellationToken ct = default);
    Task<bool> AnyCallbackAsync(string reqCode, string taskCode, CancellationToken ct = default);
    /// <summary>Adds an inbox row; the repository masks secrets in the body before it is kept.</summary>
    void Add(RcsCallbackLogEntry callback);
    string Mask(string body);
    Task<IReadOnlyList<RcsCallbackLogEntry>> ListCallbacksAsync(IReadOnlyCollection<RcsCallbackState> states, DateTimeOffset since, int take, CancellationToken ct = default);
}

public sealed record RcsCallbackFields(string? ReqCode, string? Method, string? TaskCode, string? RobotCode, string? PositionCode, string? BodyHash);
public sealed record StoredCallback(Guid Id, bool IsNew, RcsCallbackState State);
public sealed record RcsCorrelation(Guid? SessionId, RcsSessionState? SessionState, RcsSessionOwner Owner, Guid OwnerId, string RequestCode);
public sealed record RcsContinueClaim(RcsContinueRequest? Request, bool Send, bool BlockChanged = false);

public sealed record RcsSessionView(Guid Id, string Owner, Guid? OwnerId, string RequestCode, string? RcsTaskId, string TaskIdSource, string? TaskTyp, string State, string? LastRcsStatus, string? Note, DateTimeOffset UpdatedAt);
public sealed record RcsContinueView(Guid Id, Guid SessionId, string RequestCode, string? RcsTaskId, string Destination, string State, string? ReqCode, int Attempts, string? BlockReason, string? ResponseCode, string? ResponseMessage, string? ResolvedBy, DateTimeOffset UpdatedAt);
public sealed record RcsCallbackView(Guid Id, DateTimeOffset ReceivedAt, string State, string? Method, string? TaskCode, string? RobotCode, string? Position, string? ReqCode, Guid? SessionId, int Duplicates, string? Message);
public sealed record RcsAttention(IReadOnlyList<RcsSessionView> Sessions, IReadOnlyList<RcsContinueView> ContinueRequests, IReadOnlyList<RcsCallbackView> Callbacks);

/// <summary>
/// CR-080: the persistent side of the WCS - RCS integration: sessions, the continueTask outbox and the callback inbox. It sends nothing and decides no business step:
/// it never confirms a pick or a drop, never completes or fails a task and never releases an AGV, a rack or a reservation.
/// </summary>
public sealed class RcsIntegrationService(IUnitOfWork uow, IRcsIntegrationRepository repo, ITransportTaskRepository tasks, IRoutingRepository routing, ILocationRepository locations, IClock clock, IRcsPlanRepository planRepo)
{
    public static string TriggerKey(string destinationCode) => "destination:" + destinationCode;

    // ================================================================================ sessions
    /// <summary>Saves the session BEFORE genAgvSchedulingTask is sent, so a callback or a restart always finds it.</summary>
    public Task BeginCreateAsync(string requestCode, string createReqCode, string? taskTyp, string? agvCode, CancellationToken ct = default) => uow.ExecuteAsync(async t =>
    {
        if (await repo.GetSessionByRequestCodeAsync(requestCode, t) is not null) return 0;
        var (kind, id) = await repo.FindOwnerAsync(requestCode, t);
        repo.Add(RcsTaskSession.Create(requestCode, kind, id, createReqCode, taskTyp, agvCode, clock.UtcNow));
        return 0;
    }, ct);

    public Task RecordCreateAsync(string requestCode, RcsCallOutcome outcome, string? returnedTaskId, CancellationToken ct = default) => uow.ExecuteAsync(async t =>
    {
        if (await repo.GetSessionByRequestCodeAsync(requestCode, t) is not { } s) return 0;
        var now = clock.UtcNow;
        s.CreateAnswered(outcome switch { RcsCallOutcome.Accepted => RcsSessionState.Active, RcsCallOutcome.Rejected => RcsSessionState.CreateRejected, _ => RcsSessionState.CreateUnknown }, now);
        if (outcome == RcsCallOutcome.Accepted && !string.IsNullOrWhiteSpace(returnedTaskId) && !s.ConfirmTaskId(returnedTaskId.Trim(), RcsTaskIdSource.CreateResponse, now))
            s.SetNote($"The RCS returned another task id ({returnedTaskId.Trim()}); the first one is kept", now);
        return 0;
    }, ct);

    public Task<RcsTaskSession?> FindSessionAsync(string requestCode, CancellationToken ct = default) => uow.ExecuteAsync(t => repo.GetSessionByRequestCodeAsync(requestCode, t), ct);

    /// <summary>queryTaskStatus listed the task: that confirms the id the RCS knows it by.</summary>
    public Task ConfirmByQueryAsync(string requestCode, string rcsTaskId, CancellationToken ct = default) => uow.ExecuteAsync(async t =>
    {
        if (await repo.GetSessionByRequestCodeAsync(requestCode, t) is not { } s) return 0;
        var now = clock.UtcNow;
        s.ConfirmTaskId(rcsTaskId, RcsTaskIdSource.StatusQuery, now);
        s.CreateAnswered(RcsSessionState.Active, now);
        return 0;
    }, ct);

    /// <summary>
    /// What queryTaskStatus says about the TASK. Completed closes nothing; Cancelled / Interrupted flag the owner for an Admin. Nothing is released and no state of the business is changed.
    /// </summary>
    public Task RecordStatusAsync(Guid sessionId, RcsTaskStatus status, CancellationToken ct = default) => uow.ExecuteAsync(async t =>
    {
        if (await repo.GetSessionAsync(sessionId, t) is not { } s || s.State == RcsSessionState.Closed) return 0;
        var now = clock.UtcNow;
        RcsSessionState? next = status switch
        {
            RcsTaskStatus.Completed => RcsSessionState.RcsCompleted, RcsTaskStatus.Cancelled => RcsSessionState.RcsCancelled, RcsTaskStatus.Interrupted => RcsSessionState.RcsInterrupted, _ => null,
        };
        var ended = next is not null && s.State != next;
        s.Observe(status.ToString(), next, now);
        if (!ended) return 0;
        foreach (var c in await repo.ListContinuesAsync([RcsContinueState.Pending], 500, t))
            if (c.SessionId == s.Id) c.Cancel($"The RCS reports the task {status}; nothing is sent", now);
        if (s.OwnerKind == RcsSessionOwner.Task && s.OwnerId is { } taskId && await tasks.GetAsync(taskId, t) is { IsTerminal: false } task)
        {
            if (status == RcsTaskStatus.Completed) task.NoteIfChanged("RCS_REPORTED_COMPLETED", "The RCS reports its task completed; WCS completes only on a confirmed drop", "RCS", now, HistoryDetail.Of("RCS_REPORTED_COMPLETED"));
            else if (task.State != TaskState.CancelPending)
                task.RequireReconciliation($"The RCS reports its task {status}; the task, the AGV, the rack and the reservations are kept", now, HistoryDetail.Of("RCS_TASK_ENDED_EXTERNALLY", ("status", status)));
        }
        else if (s.OwnerKind == RcsSessionOwner.Leg && s.OwnerId is { } legId)
            await LegEventAsync(legId, status switch { RcsTaskStatus.Completed => "LEG_RCS_REPORTED_COMPLETED", RcsTaskStatus.Cancelled => "LEG_RCS_CANCELLED", _ => "LEG_RCS_INTERRUPTED" },
                $"The RCS reports its task {status}; nothing is confirmed and nothing is released", t);
        return 0;
    }, ct);

    /// <summary>An RCS-completed session is closed by itself only when the business is completed, no PLC station is involved and no continueTask is undecided.</summary>
    public Task TryCloseAsync(Guid sessionId, CancellationToken ct = default) => uow.ExecuteAsync(async t =>
    {
        if (await repo.GetSessionAsync(sessionId, t) is not { State: RcsSessionState.RcsCompleted } s) return 0;
        var now = clock.UtcNow;
        var (done, _, places) = await OwnerAsync(s, t);
        if (!done) { s.SetNote("WAITING_BUSINESS: the drop of the rack is not confirmed", now); return 0; }
        if ((await repo.ListContinuesAsync([RcsContinueState.Sending, RcsContinueState.Rejected, RcsContinueState.Unknown], 500, t)).Any(c => c.SessionId == s.Id))
        { s.SetNote("WAITING_CONTINUE_DECISION: a continueTask request has no accepted result", now); return 0; }
        var plc = places.Where(p => p.RequiresPlcPermission).Select(p => p.Code).Distinct().ToList();
        // CR-086: a planned leg whose PLC cycle WCS ran itself (every step completed) has nothing left to check
        if (plc.Count > 0 && s is { OwnerKind: RcsSessionOwner.Leg, OwnerId: { } planned } && await planRepo.ListStatesAsync(planned, t) is { Count: 2 } steps && steps.All(x => x.Stage == LegTriggerStage.Completed)) plc.Clear();
        if (plc.Count > 0) { s.SetNote($"WAITING_PLC: {string.Join(", ", plc)} is a PLC station and the PLC cycle is not integrated; an Admin closes after checking it", now); return 0; }
        s.Close("WCS", "RCS completed and drop confirmed; no PLC station", now);
        return 0;
    }, ct);

    private async Task<(bool Completed, bool Terminal, IReadOnlyList<Domain.Locations.Location> Places)> OwnerAsync(RcsTaskSession s, CancellationToken t)
    {
        var places = new List<Domain.Locations.Location>();
        if (s.OwnerKind == RcsSessionOwner.Task && s.OwnerId is { } taskId && await tasks.GetAsync(taskId, t) is { } task)
        {
            foreach (var id in new[] { task.SourceLocationId, task.RequestLocationId, task.DestinationLocationId })
                if (id is { } l && await locations.GetAsync(l, t) is { } location) places.Add(location);
            return (task.State == TaskState.Completed, task.IsTerminal, places);
        }
        if (s.OwnerKind == RcsSessionOwner.Leg && s.OwnerId is { } legId && await routing.GetLegAsync(legId, t) is { } leg)
        {
            foreach (var code in new[] { leg.SourceLocationCode, leg.DestinationLocationCode })
                if (code is not null && await locations.GetByCodeAsync(code, t) is { } location) places.Add(location);
            return (leg.State == LegState.Completed, leg.IsTerminal, places);
        }
        return (false, false, places);
    }

    private async Task LegEventAsync(Guid legId, string kind, string detail, CancellationToken t)
    {
        if (await routing.GetLegAsync(legId, t) is not { } leg) return;
        routing.Add(new RoutingEvent(leg.OrderId, leg.Id, null, kind, detail.Length > 1000 ? detail[..1000] : detail, "RCS", clock.UtcNow));
    }

    /// <summary>Sessions in these states whose status was not asked for at least this long (a new session waits one interval before its first query).</summary>
    public Task<IReadOnlyList<RcsTaskSession>> SessionsDueAsync(IReadOnlyCollection<RcsSessionState> states, TimeSpan notCheckedFor, CancellationToken ct = default) =>
        uow.ExecuteAsync(t => repo.ListSessionsAsync(states, notCheckedFor > TimeSpan.Zero ? clock.UtcNow - notCheckedFor : null, 50, t), ct);

    // ================================================================================ continueTask outbox
    /// <summary>
    /// Stages the request INSIDE the caller's unit of work, so the decision to continue and the request are committed together. Does nothing without an RCS session (the Simulator has none).
    /// </summary>
    public async Task EnqueueContinueAsync(string requestCode, string destinationCode, CancellationToken ct = default)
    {
        if (await repo.GetSessionByRequestCodeAsync(requestCode, ct) is not { } s) return;
        if (await repo.GetContinueAsync(requestCode, TriggerKey(destinationCode), ct) is null) repo.Add(RcsContinueRequest.Create(s.Id, requestCode, TriggerKey(destinationCode), destinationCode, clock.UtcNow));
    }

    /// <summary>CR-083: the same outbox for a continueTask of one sub task (trigger key "seq:n"). Staged INSIDE the caller's unit of work.</summary>
    public async Task EnqueueSequenceAsync(string requestCode, string triggerKey, string stationCode, CancellationToken ct = default)
    {
        if (await repo.GetSessionByRequestCodeAsync(requestCode, ct) is not { } s) return;
        if (await repo.GetContinueAsync(requestCode, triggerKey, ct) is null) repo.Add(RcsContinueRequest.Create(s.Id, requestCode, triggerKey, stationCode, clock.UtcNow));
    }

    public Task<RcsContinueRequest?> GetContinueAsync(string requestCode, string destinationCode, CancellationToken ct = default) =>
        uow.ExecuteAsync(t => repo.GetContinueAsync(requestCode, TriggerKey(destinationCode), t), ct);

    private async Task<RcsContinueRequest?> RowAsync(RcsTaskSession s, string destinationCode, CancellationToken t, string? triggerKey = null)
    {
        var key = triggerKey ?? TriggerKey(destinationCode);
        if (await repo.GetContinueAsync(s.RequestCode, key, t) is { } row) return row;
        var created = RcsContinueRequest.Create(s.Id, s.RequestCode, key, destinationCode, clock.UtcNow);
        repo.Add(created);
        return created;
    }

    /// <summary>Notes why nothing can be sent yet. True when the reason is new (so it is recorded once, not on every pass).</summary>
    public Task<bool> BlockContinueAsync(string requestCode, string destinationCode, string reason, CancellationToken ct = default, string? triggerKey = null) => uow.ExecuteAsync(async t =>
    {
        if (await repo.GetSessionByRequestCodeAsync(requestCode, t) is not { } s) return false;
        var row = await RowAsync(s, destinationCode, t, triggerKey);
        return row!.Block(reason, clock.UtcNow);
    }, ct);

    /// <summary>Takes the right to send the request ONCE. Send = false when it was already sent, cannot be sent yet or has no session.</summary>
    public Task<RcsContinueClaim> ClaimContinueAsync(string requestCode, string destinationCode, string reqCode, CancellationToken ct = default, string? triggerKey = null) => uow.ExecuteAsync(async t =>
    {
        if (await repo.GetSessionByRequestCodeAsync(requestCode, t) is not { } s) return new RcsContinueClaim(null, false);
        var row = (await RowAsync(s, destinationCode, t, triggerKey))!;
        var now = clock.UtcNow;
        if (row.State != RcsContinueState.Pending) return new RcsContinueClaim(row, false);
        if (s.IsRcsTerminal) { row.Cancel($"The RCS task is {s.State}; nothing is sent", now); return new RcsContinueClaim(row, false); }
        if (s.RcsTaskId is not { } id) { var changed = row.Block("RCS_TASK_ID_UNCONFIRMED: the RCS has not confirmed the task id of this task", now); return new RcsContinueClaim(row, false, changed); }
        row.MarkSending(reqCode, id, now);
        return new RcsContinueClaim(row, true);
    }, ct);

    public Task RecordContinueAsync(Guid id, RcsContinueState state, string? responseCode, string? message, int? httpStatus, CancellationToken ct = default) => uow.ExecuteAsync(async t =>
    {
        if (await repo.GetContinueByIdAsync(id, t) is not { State: RcsContinueState.Sending } row) return 0;
        row.Answered(state, responseCode, message, httpStatus, clock.UtcNow);
        if (await repo.GetSessionAsync(row.SessionId, t) is { OwnerKind: RcsSessionOwner.Leg, OwnerId: { } legId })
            await LegEventAsync(legId, state switch { RcsContinueState.Accepted => "LEG_CONTINUE_ACCEPTED", RcsContinueState.Rejected => "LEG_CONTINUE_REJECTED", _ => "LEG_CONTINUE_UNKNOWN" },
                state == RcsContinueState.Accepted ? $"continueTask accepted for {row.DestinationCode} (accepted is not carried out)" : $"continueTask for {row.DestinationCode} is not accepted; held for an Admin, not sent again: {message}", t);
        return 0;
    }, ct);

    /// <summary>A request still "Sending" long after the HTTP timeout was interrupted (restart): its result is unknown and it is not sent again.</summary>
    public Task ExpireSendingAsync(TimeSpan olderThan, CancellationToken ct = default) => uow.ExecuteAsync(async t =>
    {
        var now = clock.UtcNow;
        foreach (var row in await repo.ListContinuesAsync([RcsContinueState.Sending], 200, t))
            if (row.SentAt is { } sent && now - sent > olderThan) row.Answered(RcsContinueState.Unknown, null, "WCS stopped or lost the request while it was being sent; the result is unknown", null, now);
        return 0;
    }, ct);

    /// <summary>The never-sent requests of routing legs that are due. Task requests are driven by the task itself.</summary>
    public Task<IReadOnlyList<RcsContinueRequest>> DueLegContinuesAsync(TimeSpan fresh, TimeSpan blocked, CancellationToken ct = default) => uow.ExecuteAsync<IReadOnlyList<RcsContinueRequest>>(async t =>
    {
        var now = clock.UtcNow; var due = new List<RcsContinueRequest>();
        foreach (var row in await repo.ListContinuesAsync([RcsContinueState.Pending], 200, t))
        {
            if (now - row.UpdatedAt < (row.BlockReason is null ? fresh : blocked)) continue;
            if (await repo.GetSessionAsync(row.SessionId, t) is not { OwnerKind: RcsSessionOwner.Leg, OwnerId: { } legId }) continue;
            if (await routing.GetLegAsync(legId, t) is not { IsTerminal: false }) { row.Cancel("The leg has ended", now); continue; }
            due.Add(row);
        }
        return due;
    }, ct);

    // ================================================================================ Admin
    private static string Required(string? reason) => string.IsNullOrWhiteSpace(reason) ? throw AppException.Validation("REASON_REQUIRED", "A reason is required.") : reason.Trim();

    private async Task<(RcsContinueRequest, RcsTaskSession)> HeldAsync(Guid id, CancellationToken t)
    {
        var row = await repo.GetContinueByIdAsync(id, t) ?? throw AppException.NotFound("RCS_CONTINUE_NOT_FOUND", "continueTask request not found.");
        if (!row.IsHeld) throw AppException.Rejected("RCS_CONTINUE_NOT_HELD", $"The request is {row.State}; only a rejected or unknown one can be decided.");
        return (row, (await repo.GetSessionAsync(row.SessionId, t))!);
    }

    /// <summary>Admin: send the SAME request (same reqCode) once more.</summary>
    public Task<string> ResendContinueAsync(Guid id, string? reason, string user, CancellationToken ct = default) => uow.ExecuteAsync(async t =>
    {
        var why = Required(reason);
        var (row, s) = await HeldAsync(id, t);
        if (s.IsRcsTerminal) throw AppException.Rejected("RCS_TASK_ENDED", $"The RCS task is {s.State}; nothing can be sent for it.");
        row.Resend(user, why, clock.UtcNow);
        return row.State.ToString();
    }, ct);

    /// <summary>Admin: the sub task was seen to continue (on the RCS or on site). Nothing is sent.</summary>
    public Task<string> ConfirmContinueAsync(Guid id, string? reason, string user, CancellationToken ct = default) => uow.ExecuteAsync(async t =>
    {
        var why = Required(reason);
        var (row, s) = await HeldAsync(id, t);
        row.Confirm(user, why, clock.UtcNow);
        if (s is { OwnerKind: RcsSessionOwner.Leg, OwnerId: { } legId }) await LegEventAsync(legId, "LEG_CONTINUE_CONFIRMED", $"{user} confirmed the continuation to {row.DestinationCode}: {why}", t);
        return row.State.ToString();
    }, ct);

    /// <summary>Admin: close a session whose RCS task and WCS work have both ended, after checking what WCS cannot check (the PLC).</summary>
    public Task<string> CloseSessionAsync(Guid id, string? reason, string user, CancellationToken ct = default) => uow.ExecuteAsync(async t =>
    {
        var why = Required(reason);
        var s = await repo.GetSessionAsync(id, t) ?? throw AppException.NotFound("RCS_SESSION_NOT_FOUND", "RCS session not found.");
        if (s.State == RcsSessionState.Closed) return s.State.ToString();
        if (!s.IsRcsTerminal) throw AppException.Rejected("RCS_TASK_NOT_ENDED", $"The RCS task is not known to have ended (session {s.State}).");
        if (s.OwnerKind != RcsSessionOwner.Unknown && !(await OwnerAsync(s, t)).Terminal) throw AppException.Rejected("RCS_OWNER_NOT_ENDED", "The WCS task / leg of this session has not ended.");
        s.Close(user, why, clock.UtcNow);
        return s.State.ToString();
    }, ct);

    public Task<RcsAttention> AttentionAsync(CancellationToken ct = default) => uow.ExecuteAsync(async t =>
    {
        var sessions = await repo.ListSessionsAsync([RcsSessionState.CreateUnknown, RcsSessionState.RcsCompleted, RcsSessionState.RcsCancelled, RcsSessionState.RcsInterrupted], null, 200, t);
        var continues = await repo.ListContinuesAsync([RcsContinueState.Pending, RcsContinueState.Rejected, RcsContinueState.Unknown], 200, t);
        var callbacks = await repo.ListCallbacksAsync([RcsCallbackState.Received, RcsCallbackState.Unmatched, RcsCallbackState.Unclassified, RcsCallbackState.Conflict, RcsCallbackState.NeedsReview, RcsCallbackState.Failed, RcsCallbackState.Invalid], DateTimeOffset.MinValue, 200, t);
        return new RcsAttention(
            sessions.Select(s => new RcsSessionView(s.Id, s.OwnerKind.ToString(), s.OwnerId, s.RequestCode, s.RcsTaskId, s.TaskIdSource.ToString(), s.TaskTyp, s.State.ToString(), s.LastRcsStatus, s.Note, s.UpdatedAt)).ToList(),
            continues.Where(c => c.State != RcsContinueState.Pending || c.BlockReason is not null).Select(c => new RcsContinueView(c.Id, c.SessionId, c.RequestCode, c.RcsTaskId, c.DestinationCode, c.State.ToString(), c.ReqCode, c.Attempts, c.BlockReason, c.ResponseCode, c.ResponseMessage, c.ResolvedBy, c.UpdatedAt)).ToList(),
            callbacks.Select(c => new RcsCallbackView(c.Id, c.ReceivedAt, c.State.ToString(), c.Method, c.TaskCode, c.RobotCode, c.PositionCode, c.ReqCode, c.SessionId, c.DuplicateCount, c.ErrorMessage)).ToList());
    }, ct);

    // ================================================================================ callback inbox
    /// <summary>Saves the callback (its own committed transaction). The same content again only counts; another content under the same reqCode and taskCode is a conflict.</summary>
    public Task<StoredCallback> StoreCallbackAsync(RcsCallbackFields f, string body, string path, string? source, bool valid, CancellationToken ct = default) => uow.ExecuteAsync(async t =>
    {
        var keyed = f is { ReqCode: { Length: > 0 and <= 64 }, TaskCode: { Length: > 0 and <= 64 }, BodyHash: not null };
        if (keyed && await repo.FindCallbackAsync(f.ReqCode!, f.TaskCode!, f.BodyHash!, t) is { } known) { known.Repeated(); return new StoredCallback(known.Id, false, known.State); }
        var conflict = keyed && await repo.AnyCallbackAsync(f.ReqCode!, f.TaskCode!, t);
        var state = !valid ? RcsCallbackState.Invalid : conflict ? RcsCallbackState.Conflict : RcsCallbackState.Received;
        var row = new RcsCallbackLogEntry(Guid.NewGuid(), clock.UtcNow, "agvCallback", path, source);
        row.Describe(f.ReqCode, f.Method, f.TaskCode, f.RobotCode, f.PositionCode, keyed ? f.BodyHash : null, repo.Mask(body), state);
        if (conflict) row.Finish(RcsCallbackState.Conflict, null, "The same reqCode and taskCode arrived before with another content; nothing was applied", clock.UtcNow);
        repo.Add(row);
        return new StoredCallback(row.Id, true, state);
    }, ct);

    public Task RecordCallbackResponseAsync(Guid id, string responseJson, CancellationToken ct = default) => uow.ExecuteAsync(async t =>
    {
        if (await repo.GetCallbackAsync(id, t) is { } row) row.Answered(responseJson);
        return 0;
    }, ct);

    public Task FinishCallbackAsync(Guid id, RcsCallbackState state, Guid? sessionId, string? message, CancellationToken ct = default) => uow.ExecuteAsync(async t =>
    {
        if (await repo.GetCallbackAsync(id, t) is { } row) row.Finish(state, sessionId, message, clock.UtcNow);
        return 0;
    }, ct);

    /// <summary>Stored callbacks that may now be handled: not processed, not matched or failed, looked at long enough ago.</summary>
    public Task<IReadOnlyList<RcsCallbackLogEntry>> CallbacksToReplayAsync(TimeSpan window, TimeSpan pause, CancellationToken ct = default) => uow.ExecuteAsync<IReadOnlyList<RcsCallbackLogEntry>>(async t =>
    {
        var now = clock.UtcNow;
        var rows = await repo.ListCallbacksAsync([RcsCallbackState.Received, RcsCallbackState.Unmatched, RcsCallbackState.Failed], now - window, 200, t);
        return rows.Where(r => r.ReqCode is not null && r.TaskCode is not null && now - (r.ProcessedAt ?? r.ReceivedAt) >= pause).OrderBy(r => r.ReceivedAt).ToList();
    }, ct);

    /// <summary>taskCode -> session (official id or supplied taskCode); a task created before CR-080 is found by its stored RCS code.</summary>
    public Task<RcsCorrelation?> CorrelateAsync(string taskCode, CancellationToken ct = default) => uow.ExecuteAsync<RcsCorrelation?>(async t =>
    {
        var s = await repo.FindSessionByTaskCodeAsync(taskCode, t);
        if (s is { OwnerId: { } owner }) return new RcsCorrelation(s.Id, s.State, s.OwnerKind, owner, s.RequestCode);
        if (await tasks.GetByRcsTaskCodeAsync(taskCode, t) is { } task) return new RcsCorrelation(s?.Id, s?.State, RcsSessionOwner.Task, task.Id, task.RcsRequestCode);
        return null;
    }, ct);

    /// <summary>A callback whose method has no agreed meaning is written on its owner for information. Nothing else happens.</summary>
    public Task NoteCallbackAsync(RcsCorrelation c, string method, string? position, CancellationToken ct = default) => uow.ExecuteAsync(async t =>
    {
        var where = string.IsNullOrWhiteSpace(position) ? "-" : position;
        if (c.Owner == RcsSessionOwner.Task && await tasks.GetAsync(c.OwnerId, t) is { } task)
            task.Note("RCS_CALLBACK_RECORDED", $"{method} at {where}", "RCS", clock.UtcNow, HistoryDetail.Of("RCS_CALLBACK_RECORDED", ("method", method), ("position", where)));
        else if (c.Owner == RcsSessionOwner.Leg) await LegEventAsync(c.OwnerId, "LEG_RCS_CALLBACK", $"{method} at {where} (recorded only)", t);
        return 0;
    }, ct);
}
