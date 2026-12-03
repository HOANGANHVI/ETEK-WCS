namespace WCS.Domain.Routing;

/// <summary>
/// CR-083: how the legs of ONE process run on the real RCS when each continueTask is released by the PLC: the task template, the two positions and, for the pick and for the drop, the callback that says the AMR
/// arrived, the sub task to continue and the callback that says it left. Everything is data an Admin enters; no position, template or sequence is built into the code.
/// </summary>
public class ProcessRcsPlan
{
    private ProcessRcsPlan() { }

    public ProcessRcsPlan(string processCode) => ProcessCode = processCode;

    public string ProcessCode { get; private set; } = default!;
    public bool Enabled { get; private set; }
    public string PlanJson { get; private set; } = "{}";
    public DateTimeOffset UpdatedAt { get; private set; }
    public string UpdatedBy { get; private set; } = "";

    public void Save(bool enabled, string planJson, string actor, DateTimeOffset now) { Enabled = enabled; PlanJson = planJson; UpdatedBy = actor; UpdatedAt = now; }
}

public enum LegPhase { Pick = 1, Drop = 2 }

/// <summary>
/// AwaitArrival → (callback) AwaitPermission → (PLC ready) Continuing → (callback "left") AwaitCompletion → (PLC mission completed = 2) Completed. Failed = the PLC reported failure (1); an Admin decides.
/// </summary>
/// <summary>CR-107: AwaitManualTrigger = the PLC permitted, the operator releases the AMR (manual trigger mode); Paused = the station dropped its request before the AMR was let in (an operator decides).</summary>
public enum LegTriggerStage { AwaitArrival = 1, AwaitPermission = 2, Continuing = 3, AwaitCompletion = 4, Completed = 5, Failed = 6, AwaitManualTrigger = 7, Paused = 8 }

/// <summary>CR-083: where one phase (pick or drop) of a leg stands. Stored, so a restart continues at the same step and sends nothing again.</summary>
public class LegTriggerState
{
    private LegTriggerState() { }

    public LegTriggerState(Guid legId, Guid orderId, LegPhase phase, DateTimeOffset now)
    {
        Id = Guid.NewGuid(); LegId = legId; OrderId = orderId; Phase = phase; Stage = LegTriggerStage.AwaitArrival; UpdatedAt = now;
    }

    public Guid Id { get; private set; }
    public Guid LegId { get; private set; }
    public Guid OrderId { get; private set; }
    public LegPhase Phase { get; private set; }
    public LegTriggerStage Stage { get; private set; }
    public DateTimeOffset? ArrivedAt { get; private set; }
    public string? ArrivedBy { get; private set; }
    public DateTimeOffset? PermittedAt { get; private set; }
    public string? PermittedBy { get; private set; }
    public DateTimeOffset? LeftAt { get; private set; }
    public string? LeftBy { get; private set; }
    public DateTimeOffset? CompletedAt { get; private set; }
    public string? Note { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }
    public uint Version { get; private set; }

    public void Arrived(string by, DateTimeOffset now) { Stage = LegTriggerStage.AwaitPermission; ArrivedAt = now; ArrivedBy = by; UpdatedAt = now; Note = null; }
    public void Permitted(string by, DateTimeOffset now) { Stage = LegTriggerStage.Continuing; PermittedAt = now; PermittedBy = by; UpdatedAt = now; Note = null; }
    public void Left(string by, DateTimeOffset now) { Stage = LegTriggerStage.AwaitCompletion; LeftAt = now; LeftBy = by; UpdatedAt = now; Note = null; }
    public void Complete(DateTimeOffset now) { Stage = LegTriggerStage.Completed; CompletedAt = now; UpdatedAt = now; Note = null; }
    public void Fail(string note, DateTimeOffset now) { Stage = LegTriggerStage.Failed; Note = note.Length > 600 ? note[..600] : note; UpdatedAt = now; }
    /// <summary>CR-107: the PLC permitted; in the manual trigger mode the operator releases the AMR.</summary>
    public void AwaitTrigger(DateTimeOffset now) { Stage = LegTriggerStage.AwaitManualTrigger; Note = "PLC_READY: waits for the operator"; UpdatedAt = now; }
    /// <summary>CR-107: the station dropped its request before the AMR was let in.</summary>
    public void Pause(string note, DateTimeOffset now) { Stage = LegTriggerStage.Paused; Note = note.Length > 600 ? note[..600] : note; UpdatedAt = now; }
    /// <summary>CR-107: the operator lets the step go on: back to waiting for the AMR, or for the PLC permission.</summary>
    public void Resume(string note, DateTimeOffset now) { Stage = ArrivedAt is null ? LegTriggerStage.AwaitArrival : LegTriggerStage.AwaitPermission; Note = note; UpdatedAt = now; }
    /// <summary>CR-107: the AMR arrived while the step is paused: recorded, the step stays paused.</summary>
    public void ArrivedWhilePaused(string by, DateTimeOffset now) { ArrivedAt = now; ArrivedBy = by; UpdatedAt = now; }
    /// <summary>An Admin lets a failed step wait for the PLC again (after checking the station).</summary>
    public void Retry(string note, DateTimeOffset now)
    {   // CR-086: back to the step that failed: waiting for the permission (nothing was released) or for the completion
        if (PermittedAt is null) { Stage = LegTriggerStage.AwaitPermission; ArrivedAt = now; }
        else Stage = LegTriggerStage.AwaitCompletion;
        Note = note; UpdatedAt = now;
    }
}
