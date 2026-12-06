namespace WCS.Domain.Routing;

/// <summary>
/// CR-086: the last value WCS read of one PLC → WCS signal of a station, when it changed, and whether the request it carries was taken. Stored, so a restart neither repeats a request nor
/// accepts a value that was already there before the step began.
/// </summary>
public class PlcSignalMemory
{
    private PlcSignalMemory() { }

    public PlcSignalMemory(string station, string signal, int value, DateTimeOffset now) { Station = station; Signal = signal; Value = value; ChangedAt = Stored(now); }

    /// <summary>The database keeps microseconds: the time compared and used in the request key is the stored one, before and after a reload.</summary>
    private static DateTimeOffset Stored(DateTimeOffset t) => new(t.Ticks - t.Ticks % 10, t.Offset);

    public string Station { get; private set; } = default!;
    public string Signal { get; private set; } = default!;
    public int Value { get; private set; }
    public DateTimeOffset ChangedAt { get; private set; }
    /// <summary>The current value was used (an order or a receive request was recorded, or a step took it).</summary>
    public bool Handled { get; private set; }
    /// <summary>Why the current value could not be used yet (recorded once per reason).</summary>
    public string? Note { get; private set; }
    /// <summary>The order created by the current request value.</summary>
    public Guid? OrderId { get; private set; }
    public uint Version { get; private set; }

    public bool Change(int value, DateTimeOffset now)
    {
        if (Value == value) return false;
        Value = value; ChangedAt = Stored(now); Handled = false; Note = null; return true;
    }
    /// <summary>CR-097: an Admin offers the value that stands there as a new one: it is processed again, with its own time (so its own request key).</summary>
    public void Offer(DateTimeOffset now) { Handled = false; Note = OperatorOffer; OrderId = null; ChangedAt = Stored(now); }
    /// <summary>CR-107: notes of the manual trigger mode: a request waiting for an operator, and one an operator released.</summary>
    public const string ManualCreateNote = "MANUAL_CREATE", OperatorOffer = "OPERATOR_OFFER";
    /// <summary>CR-135: a request raised again within the bounce time is not dropped: it waits (unhandled) until the time has passed, and is cleared when the signal returns to 0.</summary>
    public const string BounceDeferredNote = "REQUEST_BOUNCE_DEFERRED";
    /// <summary>CR-101: the value is looked at and will never create anything (a bouncing signal, or the station already has an order).</summary>
    public void Ignore(string note) { Handled = true; Note = note.Length > 500 ? note[..500] : note; }
    /// <summary>CR-101: an Admin refuses to create the order again. The order id is forgotten, so the value is not offered for confirmation any more.</summary>
    public void Dismiss(string note) { Handled = true; OrderId = null; Note = note.Length > 500 ? note[..500] : note; }
    public void Take(Guid? orderId) { Handled = true; Note = null; if (orderId is not null) OrderId = orderId; }
    public bool Refuse(string note) { var text = note.Length > 500 ? note[..500] : note; if (Note == text) return false; Note = text; return true; }
}

/// <summary>Pending = to be sent. Sent = the PLC accepted the write. Shadow = the plan runs in shadow: nothing was sent. Failed = refused, nothing reached the PLC; it is tried again.
/// Unknown = it may have reached the PLC and the value read back does not prove it: never sent again by itself.</summary>
public enum PlcWriteState { Pending = 1, Sent = 2, Shadow = 3, Failed = 4, Unknown = 5, Cancelled = 6 }

/// <summary>CR-086: one value WCS wants in one WCS → PLC register. Saved before it is sent. WCS never writes 0 to clear a signal: the PLC does (project owner).</summary>
public class PlcWriteRecord
{
    private PlcWriteRecord() { }

    public PlcWriteRecord(string station, string signal, int value, Guid orderId, bool shadow, DateTimeOffset now)
    {
        Id = Guid.NewGuid(); Station = station; Signal = signal; Value = value; OrderId = orderId; Shadow = shadow; State = PlcWriteState.Pending; CreatedAt = UpdatedAt = now;
    }

    public Guid Id { get; private set; }
    public string Station { get; private set; } = default!;
    public string Signal { get; private set; } = default!;
    public int Value { get; private set; }
    public Guid OrderId { get; private set; }
    public bool Shadow { get; private set; }
    public PlcWriteState State { get; private set; }
    public int Attempts { get; private set; }
    public string? Detail { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }
    public uint Version { get; private set; }

    public bool IsOpen => State is PlcWriteState.Pending or PlcWriteState.Failed;

    public void Result(PlcWriteState state, string? detail, DateTimeOffset now)
    {
        if (state != PlcWriteState.Cancelled && state != PlcWriteState.Shadow) Attempts++;
        State = state; Detail = detail is { Length: > 500 } ? detail[..500] : detail; UpdatedAt = now;
    }
}
