namespace WCS.Domain.Rcs;

/// <summary>CR-080: who owns an RCS session: a Phase 1 transport task or a Phase 2 routing leg. Unknown = no owner row carries the request code.</summary>
public enum RcsSessionOwner { Unknown = 0, Task = 1, Leg = 2 }

/// <summary>What WCS knows about the RCS task of a session. It says NOTHING about pick/drop, the PLC cycle or the business state.</summary>
public enum RcsSessionState { CreatePending = 1, CreateUnknown = 2, Active = 3, CreateRejected = 4, RcsCompleted = 5, RcsCancelled = 6, RcsInterrupted = 7, Closed = 8 }

/// <summary>Where the official RCS task id came from. None = not confirmed: continueTask is not sent.</summary>
public enum RcsTaskIdSource { None = 0, CreateResponse = 1, StatusQuery = 2 }

/// <summary>
/// CR-080: one RCS task as WCS knows it. Three identifiers are kept apart: <see cref="Id"/> (the WCS session), <see cref="RequestCode"/> (the taskCode WCS supplied in genAgvSchedulingTask)
/// and <see cref="RcsTaskId"/> (the task id the RCS returned; the official one for continueTask). Saved BEFORE the create request is sent.
/// </summary>
public class RcsTaskSession
{
    private RcsTaskSession() { }

    public static RcsTaskSession Create(string requestCode, RcsSessionOwner owner, Guid? ownerId, string createReqCode, string? taskTyp, string? agvCode, DateTimeOffset now) => new()
    {
        Id = Guid.NewGuid(), RequestCode = requestCode, OwnerKind = owner, OwnerId = ownerId, CreateReqCode = createReqCode, TaskTyp = taskTyp, AgvCode = agvCode,
        State = RcsSessionState.CreatePending, CreatedAt = now, UpdatedAt = now,
    };

    public Guid Id { get; private set; }
    public string RequestCode { get; private set; } = default!;
    public RcsSessionOwner OwnerKind { get; private set; }
    public Guid? OwnerId { get; private set; }
    public string CreateReqCode { get; private set; } = default!;
    public string? RcsTaskId { get; private set; }
    public RcsTaskIdSource TaskIdSource { get; private set; }
    public string? TaskTyp { get; private set; }
    public string? AgvCode { get; private set; }
    public RcsSessionState State { get; private set; }
    public string? LastRcsStatus { get; private set; }
    public DateTimeOffset? StatusCheckedAt { get; private set; }
    /// <summary>Why an RCS-completed session is still open, or how it was closed.</summary>
    public string? Note { get; private set; }
    public string? ClosedBy { get; private set; }
    public DateTimeOffset? ClosedAt { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }
    public uint Version { get; private set; }

    public bool IsRcsTerminal => State is RcsSessionState.RcsCompleted or RcsSessionState.RcsCancelled or RcsSessionState.RcsInterrupted or RcsSessionState.CreateRejected or RcsSessionState.Closed;

    /// <summary>The official id is set once; a different value later is not followed (it is reported to the caller).</summary>
    public bool ConfirmTaskId(string rcsTaskId, RcsTaskIdSource source, DateTimeOffset now)
    {
        if (RcsTaskId is not null) return string.Equals(RcsTaskId, rcsTaskId, StringComparison.Ordinal);
        RcsTaskId = rcsTaskId; TaskIdSource = source; UpdatedAt = now;
        return true;
    }

    public void CreateAnswered(RcsSessionState state, DateTimeOffset now)
    {
        if (State is not (RcsSessionState.CreatePending or RcsSessionState.CreateUnknown or RcsSessionState.CreateRejected)) return;   // a later state is never taken back
        State = state; UpdatedAt = now;
    }

    public void Observe(string status, RcsSessionState? state, DateTimeOffset now)
    {
        LastRcsStatus = status; StatusCheckedAt = now;
        if (state is { } s && State != RcsSessionState.Closed && State != s) { State = s; UpdatedAt = now; }
    }

    public void SetNote(string? note, DateTimeOffset now) { if (Note != note) { Note = note; UpdatedAt = now; } }

    public void Close(string by, string note, DateTimeOffset now) { State = RcsSessionState.Closed; ClosedBy = by; Note = note; ClosedAt = now; UpdatedAt = now; }
}

/// <summary>Pending = never sent (may be sent once). Sending / Accepted / Rejected / Unknown = it was sent: WCS never sends it again by itself.</summary>
public enum RcsContinueState { Pending = 1, Sending = 2, Accepted = 3, Rejected = 4, Unknown = 5, Confirmed = 6, Cancelled = 7 }

/// <summary>
/// CR-080: ONE logical continueTask request (outbox). Unique per request code and trigger key, so the same trigger never produces a second request; its <see cref="ReqCode"/> never changes.
/// "Accepted" means the RCS accepted the request, not that the sub task was carried out.
/// </summary>
public class RcsContinueRequest
{
    private RcsContinueRequest() { }

    public static RcsContinueRequest Create(Guid sessionId, string requestCode, string triggerKey, string destinationCode, DateTimeOffset now) => new()
    {
        Id = Guid.NewGuid(), SessionId = sessionId, RequestCode = requestCode, TriggerKey = triggerKey, DestinationCode = destinationCode, State = RcsContinueState.Pending, CreatedAt = now, UpdatedAt = now,
    };

    public Guid Id { get; private set; }
    public Guid SessionId { get; private set; }
    public string RequestCode { get; private set; } = default!;
    public string TriggerKey { get; private set; } = default!;
    public string DestinationCode { get; private set; } = default!;
    public string? ReqCode { get; private set; }
    public string? RcsTaskId { get; private set; }
    public RcsContinueState State { get; private set; }
    /// <summary>Why a Pending request cannot be sent yet.</summary>
    public string? BlockReason { get; private set; }
    public int Attempts { get; private set; }
    public DateTimeOffset? SentAt { get; private set; }
    public string? ResponseCode { get; private set; }
    public string? ResponseMessage { get; private set; }
    public int? HttpStatus { get; private set; }
    public string? ResolvedBy { get; private set; }
    public string? ResolutionNote { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }
    public uint Version { get; private set; }

    /// <summary>The request was sent and its effect is not accepted: the task / leg keeps everything it holds and an Admin decides.</summary>
    public bool IsHeld => State is RcsContinueState.Rejected or RcsContinueState.Unknown;

    public bool Block(string reason, DateTimeOffset now)
    {
        if (State != RcsContinueState.Pending) return false;
        var changed = BlockReason != reason;
        BlockReason = reason; UpdatedAt = now;   // UpdatedAt also paces the next look at a blocked request
        return changed;
    }

    public void MarkSending(string reqCode, string rcsTaskId, DateTimeOffset now)
    {
        State = RcsContinueState.Sending; ReqCode ??= reqCode; RcsTaskId = rcsTaskId; BlockReason = null; Attempts++; SentAt = now; UpdatedAt = now;
    }

    public void Answered(RcsContinueState state, string? code, string? message, int? httpStatus, DateTimeOffset now)
    {
        if (State != RcsContinueState.Sending) return;   // an Admin or an end of the task decided in the meantime
        State = state; ResponseCode = code; ResponseMessage = message is { Length: > 500 } ? message[..500] : message; HttpStatus = httpStatus; UpdatedAt = now;
    }

    /// <summary>An Admin asks for the SAME request (same reqCode) to be sent once more.</summary>
    public void Resend(string by, string note, DateTimeOffset now) { State = RcsContinueState.Pending; BlockReason = null; ResolvedBy = by; ResolutionNote = note; UpdatedAt = now; }

    /// <summary>An Admin saw on the RCS / on site that the sub task was continued.</summary>
    public void Confirm(string by, string note, DateTimeOffset now) { State = RcsContinueState.Confirmed; ResolvedBy = by; ResolutionNote = note; UpdatedAt = now; }

    public void Cancel(string reason, DateTimeOffset now) { State = RcsContinueState.Cancelled; ResolutionNote = reason; UpdatedAt = now; }
}
