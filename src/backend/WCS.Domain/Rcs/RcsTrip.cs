namespace WCS.Domain.Rcs;

/// <summary>CR-082: an Admin-declared test trip: the RCS task type, the path as typed and the points where continueTask is approved by hand. Nothing in it is built into the code.</summary>
public class RcsTripTemplate
{
    private RcsTripTemplate() { }

    public RcsTripTemplate(string name) { Id = Guid.NewGuid(); Name = name; }

    public Guid Id { get; private set; }
    public string Name { get; private set; } = default!;
    public string TaskTyp { get; private set; } = default!;
    public string? AgvCode { get; private set; }
    public string PathJson { get; private set; } = "[]";
    public string StepsJson { get; private set; } = "[]";
    public DateTimeOffset UpdatedAt { get; private set; }
    public string UpdatedBy { get; private set; } = "";

    public void Save(string taskTyp, string? agvCode, string pathJson, string stepsJson, string actor, DateTimeOffset now)
    {
        TaskTyp = taskTyp; AgvCode = agvCode; PathJson = pathJson; StepsJson = stepsJson; UpdatedBy = actor; UpdatedAt = now;
    }
}

/// <summary>Creating = the create request is being sent; CreateUnknown = its result is not known; CreateRejected = the RCS refused it; Running = the RCS task id is known; Closed = an Admin ended the test.</summary>
public enum RcsTripState { Creating = 1, CreateUnknown = 2, CreateRejected = 3, Running = 4, Closed = 5 }

public enum RcsTripResult { Passed = 1, Failed = 2 }

/// <summary>
/// CR-082: one test trip. It is NOT a transport task: it owns no AGV, rack or reservation and changes no inventory. Only one trip may be open at a time.
/// Saved BEFORE the create request is sent; the reqCode of every request is fixed and never changes.
/// </summary>
public class RcsTrip
{
    private RcsTrip() { }

    public static RcsTrip Create(Guid id, string templateName, string taskTyp, string? agvCode, string pathJson, string createReqCode, string reason, string actor, DateTimeOffset now) => new()
    {
        Id = id, TemplateName = templateName, TaskTyp = taskTyp, AgvCode = agvCode, PathJson = pathJson, CreateReqCode = createReqCode, Reason = reason,
        CreatedBy = actor, CreatedAt = now, UpdatedAt = now, State = RcsTripState.Creating, SentAt = now,
    };

    public Guid Id { get; private set; }
    public string TemplateName { get; private set; } = default!;
    public string TaskTyp { get; private set; } = default!;
    public string? AgvCode { get; private set; }
    public string PathJson { get; private set; } = "[]";
    public string CreateReqCode { get; private set; } = default!;
    public string? RcsTaskId { get; private set; }
    public RcsTripState State { get; private set; }
    public DateTimeOffset SentAt { get; private set; }
    public string? LastMessage { get; private set; }
    public string? LastRcsStatus { get; private set; }
    public DateTimeOffset? StatusCheckedAt { get; private set; }
    public string Reason { get; private set; } = default!;
    public RcsTripResult? Result { get; private set; }
    public string? CloseNote { get; private set; }
    public string? ClosedBy { get; private set; }
    public DateTimeOffset? ClosedAt { get; private set; }
    public string CreatedBy { get; private set; } = default!;
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }
    public uint Version { get; private set; }

    public bool IsOpen => State != RcsTripState.Closed;

    public void Sending(DateTimeOffset now) { State = RcsTripState.Creating; SentAt = now; UpdatedAt = now; }

    public void CreateAnswered(RcsTripState state, string? rcsTaskId, string? message, DateTimeOffset now)
    {
        if (State != RcsTripState.Creating) return;   // an Admin decided in the meantime
        State = state; RcsTaskId ??= rcsTaskId; LastMessage = Cut(message, 500); UpdatedAt = now;
    }

    /// <summary>An Admin read the task id on the RCS after a create whose answer was lost.</summary>
    public void AdoptTaskId(string rcsTaskId, DateTimeOffset now) { RcsTaskId = rcsTaskId; State = RcsTripState.Running; LastMessage = "Task id entered by an Admin"; UpdatedAt = now; }

    public void Observed(string status, DateTimeOffset now) { LastRcsStatus = Cut(status, 40); StatusCheckedAt = now; UpdatedAt = now; }

    public void Note(string? message, DateTimeOffset now) { LastMessage = Cut(message, 500); UpdatedAt = now; }

    public void Close(RcsTripResult result, string note, string actor, DateTimeOffset now) { State = RcsTripState.Closed; Result = result; CloseNote = Cut(note, 1000); ClosedBy = actor; ClosedAt = now; UpdatedAt = now; }

    private static string? Cut(string? s, int max) => s is null || s.Length <= max ? s : s[..max];
}

/// <summary>Waiting = not sent. Sending / Accepted / Rejected / Unknown = it was sent: WCS never sends it again by itself. Confirmed = an Admin saw on site that the sub task ran.</summary>
public enum RcsTripStepState { Waiting = 1, Sending = 2, Accepted = 3, Rejected = 4, Unknown = 5, Confirmed = 6 }

/// <summary>CR-082: one continueTask of a trip, sent only when an Admin approved it. "Accepted" means the RCS accepted the request, not that the AMR carried it out.</summary>
public class RcsTripStep
{
    private RcsTripStep() { }

    public RcsTripStep(Guid tripId, int order, string label, string taskSeq, string? waitPosition, string checksJson, string reqCode)
    {
        Id = Guid.NewGuid(); TripId = tripId; Order = order; Label = label; TaskSeq = taskSeq; WaitPosition = waitPosition; ChecksJson = checksJson; ReqCode = reqCode; State = RcsTripStepState.Waiting;
    }

    public Guid Id { get; private set; }
    public Guid TripId { get; private set; }
    public int Order { get; private set; }
    public string Label { get; private set; } = default!;
    public string TaskSeq { get; private set; } = default!;
    public string? WaitPosition { get; private set; }
    public string ChecksJson { get; private set; } = "[]";
    public string ReqCode { get; private set; } = default!;
    public RcsTripStepState State { get; private set; }
    public string? ApprovedBy { get; private set; }
    public DateTimeOffset? ApprovedAt { get; private set; }
    /// <summary>Whether a callback from the wait position had arrived when the step was approved.</summary>
    public bool CallbackSeen { get; private set; }
    public DateTimeOffset? SentAt { get; private set; }
    public int Attempts { get; private set; }
    public string? ResponseCode { get; private set; }
    public string? ResponseMessage { get; private set; }
    public string? ResolvedBy { get; private set; }
    public string? ResolutionNote { get; private set; }
    public uint Version { get; private set; }

    public bool IsDone => State is RcsTripStepState.Accepted or RcsTripStepState.Confirmed;
    public bool IsHeld => State is RcsTripStepState.Rejected or RcsTripStepState.Unknown;

    public void Approve(string actor, bool callbackSeen, DateTimeOffset now) { ApprovedBy = actor; ApprovedAt = now; CallbackSeen = callbackSeen; MarkSending(now); }

    public void MarkSending(DateTimeOffset now) { State = RcsTripStepState.Sending; SentAt = now; Attempts++; }

    public void Answered(RcsTripStepState state, string? code, string? message)
    {
        if (State != RcsTripStepState.Sending) return;
        State = state; ResponseCode = code; ResponseMessage = message is { Length: > 500 } ? message[..500] : message;
    }

    public void Confirm(string actor, string note) { State = RcsTripStepState.Confirmed; ResolvedBy = actor; ResolutionNote = note; }
    public void ResolvedForResend(string actor, string note) { ResolvedBy = actor; ResolutionNote = note; }
}
