using WCS.Domain.Common;

namespace WCS.Domain.Plc;

/// <summary>
/// CR-142: the "rack present" sensor bit of one Buffer (P1..P4). It is READ ONLY and is only used to compare with the stock of WCS (WCS keeps owning the inventory).
/// The PLC and the bit are chosen by an Admin; until a PLC is chosen nothing is read. The addresses P1=M9323 ... P4=M9320 are the starting values of the project owner (2026-12-07), not a workbook address.
/// </summary>
public class BufferSensor
{
    private BufferSensor() { }

    public BufferSensor(string locationCode, string? plcId, string? address, bool enabled, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(locationCode)) throw new DomainException("LOCATION_CODE_REQUIRED", "Location code is required.");
        LocationCode = locationCode.Trim(); PlcId = plcId; Address = address; Enabled = enabled; UpdatedAt = now;
    }

    /// <summary>The Buffer location this sensor belongs to (key).</summary>
    public string LocationCode { get; private set; } = default!;
    /// <summary>The PLC that holds the bit. Null = not chosen yet: nothing is read.</summary>
    public string? PlcId { get; private set; }
    /// <summary>A bit device such as M9323. Null = nothing is read.</summary>
    public string? Address { get; private set; }
    public bool Enabled { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }
    public string? UpdatedBy { get; private set; }

    public bool IsReadable => Enabled && !string.IsNullOrWhiteSpace(PlcId) && !string.IsNullOrWhiteSpace(Address);

    public void Configure(string? plcId, string? address, bool enabled, string? by, DateTimeOffset now)
    {
        PlcId = string.IsNullOrWhiteSpace(plcId) ? null : plcId.Trim();
        Address = string.IsNullOrWhiteSpace(address) ? null : address.Trim();
        Enabled = enabled; UpdatedBy = by; UpdatedAt = now;
    }
}

public enum BufferMismatchStatus { Open = 1, Resolved = 2 }

/// <summary>
/// CR-142: one request to reconcile a Buffer, because the stock of WCS and the sensor disagreed for longer than the stable time. History: it is never deleted.
/// Nothing in the stock is changed by it; an Admin decides after looking at the Buffer.
/// </summary>
public class BufferMismatch
{
    private BufferMismatch() { }

    public BufferMismatch(string locationCode, bool inventoryOccupied, bool sensorOccupied, int rackCount, DateTimeOffset now)
    {
        Id = Guid.NewGuid(); LocationCode = locationCode; InventoryOccupied = inventoryOccupied; SensorOccupied = sensorOccupied; RackCount = rackCount;
        DetectedAt = now; Status = BufferMismatchStatus.Open;
    }

    public Guid Id { get; private set; }
    public string LocationCode { get; private set; } = default!;
    /// <summary>What the stock of WCS said when the difference was recorded.</summary>
    public bool InventoryOccupied { get; private set; }
    /// <summary>What the sensor said.</summary>
    public bool SensorOccupied { get; private set; }
    public int RackCount { get; private set; }
    public DateTimeOffset DetectedAt { get; private set; }
    public BufferMismatchStatus Status { get; private set; }
    public DateTimeOffset? ResolvedAt { get; private set; }
    public string? ResolvedBy { get; private set; }
    public string? Note { get; private set; }

    public void Resolve(string by, string? note, DateTimeOffset now)
    {
        if (Status == BufferMismatchStatus.Resolved) return;   // idempotent
        Status = BufferMismatchStatus.Resolved; ResolvedAt = now; ResolvedBy = by;
        Note = string.IsNullOrWhiteSpace(note) ? null : note.Trim()[..Math.Min(note.Trim().Length, 300)];
    }
}
