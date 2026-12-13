namespace WCS.Domain.Rcs;

/// <summary>
/// CR-158 (project owner 2026-12-13): one AGV of the RCS fleet as WCS knows it. RobotCode = the code the RCS reports; Number = the value WCS writes to the PLC
/// (Mission_Feedback: which AGV received the order, 1-9); DisplayName = the name used inside WCS only (never sent to the PLC or the RCS).
/// An Admin keeps this table; WCS never numbers an AGV by itself. It replaces decision D-2 of CR-029 and the automatic numbering of CR-098 / CR-126.
/// </summary>
public class RcsAgv
{
    /// <summary>Mission_Feedback = 10 means an error, so no AGV may use it (CR-126).</summary>
    public const int MaxNumber = 9;
    public const int ErrorNumber = 10;

    private RcsAgv() { }
    public RcsAgv(string robotCode, int number, string displayName, string? by, DateTimeOffset now)
    {
        Id = Guid.NewGuid(); RobotCode = robotCode; Number = number; DisplayName = displayName; UpdatedBy = by; UpdatedAt = now;
    }

    public Guid Id { get; private set; }
    public string RobotCode { get; private set; } = "";
    public int Number { get; private set; }
    public string DisplayName { get; private set; } = "";
    public DateTimeOffset UpdatedAt { get; private set; }
    public string? UpdatedBy { get; private set; }

    public void Update(string robotCode, int number, string displayName, string? by, DateTimeOffset now)
    {
        RobotCode = robotCode; Number = number; DisplayName = displayName; UpdatedBy = by; UpdatedAt = now;
    }

    /// <summary>The label every screen and message shows: "AGV1 (22444)".</summary>
    public string Label => $"{DisplayName} ({RobotCode})";
}
