namespace WCS.Domain.Logging;

/// <summary>
/// CR-080: which fields of one business record changed, from what to what, and who caused it. Written in the SAME database transaction as the change itself, append-only.
/// <see cref="OwnerId"/> is the transport order, task or leg the change belongs to; it is null when it cannot be told (it is then found by <see cref="EntityId"/> only).
/// </summary>
public class DataChange
{
    private DataChange() { }

    public static DataChange Create(DateTimeOffset at, string entityType, Guid entityId, Guid? ownerId, string changeType, string changesJson, string source, string? actor, string? reason, string? correlationId) => new()
    {
        Id = Guid.NewGuid(), OccurredAt = at, EntityType = entityType, EntityId = entityId, OwnerId = ownerId, ChangeType = changeType, ChangesJson = changesJson, Source = source,
        Actor = Cut(actor, 100), Reason = Cut(reason, 500), CorrelationId = Cut(correlationId, 100),
    };

    public Guid Id { get; private set; }
    /// <summary>Database order of the rows (several changes can share one timestamp).</summary>
    public long Seq { get; private set; }
    public DateTimeOffset OccurredAt { get; private set; }
    public string EntityType { get; private set; } = default!;
    public Guid EntityId { get; private set; }
    public Guid? OwnerId { get; private set; }
    /// <summary>Created, Updated, StatusChanged or Deleted.</summary>
    public string ChangeType { get; private set; } = default!;
    /// <summary>[{ "field", "before", "after" }] - only the fields that changed.</summary>
    public string ChangesJson { get; private set; } = default!;
    public string Source { get; private set; } = default!;
    public string? Actor { get; private set; }
    public string? Reason { get; private set; }
    public string? CorrelationId { get; private set; }

    private static string? Cut(string? s, int max) => s is null || s.Length <= max ? s : s[..max];
}
