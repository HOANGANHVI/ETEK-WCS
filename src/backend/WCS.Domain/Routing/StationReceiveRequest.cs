namespace WCS.Domain.Routing;

/// <summary>
/// CR-079: a station asked to receive a rack, and no published process fetches one for it (a station with a delivery process is represented by its delivery order instead).
/// It is satisfied once: by the first order that puts a rack down at the station.
/// </summary>
public class StationReceiveRequest
{
    private StationReceiveRequest() { }

    public StationReceiveRequest(string locationCode, string source, DateTimeOffset now)
    {
        Id = Guid.NewGuid(); LocationCode = locationCode.Trim(); Source = source; CreatedAt = now;
    }

    public Guid Id { get; private set; }
    public string LocationCode { get; private set; } = default!;
    public string Source { get; private set; } = default!;
    public DateTimeOffset CreatedAt { get; private set; }
    /// <summary>NULL = still open.</summary>
    public DateTimeOffset? FulfilledAt { get; private set; }
    public Guid? FulfilledByOrderId { get; private set; }

    public void Fulfil(Guid orderId, DateTimeOffset now) { if (FulfilledAt is null) { FulfilledAt = now; FulfilledByOrderId = orderId; } }
    /// <summary>CR-108: the station no longer asks: closed without an order (FulfilledByOrderId stays NULL).</summary>
    public void Withdraw(DateTimeOffset now) { if (FulfilledAt is null) FulfilledAt = now; }
}
