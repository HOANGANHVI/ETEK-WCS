namespace WCS.Application.Abstractions;

/// <summary>CR-080: who is causing the changes of the current flow of control (read when a business record is saved). Set at the entry points; the innermost one wins.</summary>
public static class TraceOrigin
{
    public const string Api = "API", Operator = "Operator", RcsCallback = "RCS Callback", Worker = "Background Worker", Simulator = "Simulator", Plc = "PLC";

    private static readonly AsyncLocal<(string Source, string? Actor)?> Current = new();

    public static (string Source, string? Actor) Value => Current.Value ?? ("System", null);

    public static IDisposable Begin(string source, string? actor = null)
    {
        var previous = Current.Value;
        Current.Value = (source, actor);
        return new Restore(previous);
    }

    private sealed class Restore((string, string?)? previous) : IDisposable
    {
        public void Dispose() => Current.Value = previous;
    }
}

/// <summary>One line of the execution timeline. <see cref="Correlation"/> says how the line was linked: "exact" (by an identifier) or "station-time" (same PLC station during the transaction: not proof).</summary>
public sealed record TraceEvent(string Id, DateTimeOffset At, string Category, string Source, string? Direction, string Type, string Summary, string? Result, string Level,
    Guid? LegId, Guid? SessionId, Guid? TransactionId, string Correlation = "exact");

public sealed record Timeline(string OwnerType, Guid OwnerId, IReadOnlyDictionary<string, IReadOnlyList<string>> Identifiers, IReadOnlyList<TraceEvent> Events, bool Truncated);
public sealed record TraceBlock(string Label, string Text);
public sealed record TraceDetail(string Id, IReadOnlyDictionary<string, string?> Fields, IReadOnlyList<TraceBlock> Blocks);
public sealed record TraceHit(string OwnerType, Guid? OwnerId, string Label, string MatchedBy, string? EventId, DateTimeOffset? At);

/// <summary>CR-080: read-only view over the histories WCS already keeps, merged per transport order / task. It writes and sends nothing.</summary>
public interface ITraceQuery
{
    Task<Timeline?> ForOrderAsync(Guid orderId, DateTimeOffset? from, DateTimeOffset? to, CancellationToken ct = default);
    Task<Timeline?> ForTaskAsync(Guid taskId, DateTimeOffset? from, DateTimeOffset? to, CancellationToken ct = default);
    /// <summary>The raw data of one line (payloads, frames, before / after). Admin only.</summary>
    Task<TraceDetail?> DetailAsync(string eventId, CancellationToken ct = default);
    /// <summary>By order / task / leg / session / station transaction id, request key, RCS task id, taskCode, reqCode or robot code. Callbacks without an owner are found too.</summary>
    Task<IReadOnlyList<TraceHit>> SearchAsync(string text, CancellationToken ct = default);
}
