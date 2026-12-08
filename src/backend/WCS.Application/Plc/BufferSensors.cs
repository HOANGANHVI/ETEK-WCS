using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using WCS.Application.Abstractions;
using WCS.Application.Common;
using WCS.Domain.Common;
using WCS.Domain.Plc;

namespace WCS.Application.Plc;

/// <summary>CR-142: options of the Buffer sensors. <c>Enabled=false</c> stops the reading and the comparison (nothing else changes).</summary>
public sealed class BufferSensorOptions
{
    public const string SectionName = "BufferSensor";
    public bool Enabled { get; set; } = true;
    /// <summary>A difference between the stock and the sensor must last this long before it is recorded (a rack in motion changes the sensor first). Technical proposal, set by configuration.</summary>
    public int StableSeconds { get; set; } = 10;
    /// <summary>How often the comparison runs.</summary>
    public int EvaluateSeconds { get; set; } = 5;
    /// <summary>When a difference is recorded, the Buffer is marked "needs reconciliation" so that no order uses it until an Admin decides. The stock itself is never changed.</summary>
    public bool BlockOnMismatch { get; set; } = true;
    /// <summary>CR-147: once the stock and the sensor agree again for this long (the same flicker protection as StableSeconds), the open request is closed by the system and the Buffer is released. Negative = never automatic.</summary>
    public int ClearStableSeconds { get; set; } = 10;
}

/// <summary>What the worker reads for one Buffer: the bit address on its PLC.</summary>
public sealed record BufferSensorPoint(string LocationCode, string Address);

/// <param name="Occupied">true = a rack is there, false = no rack, null = unknown (no link, not read yet, bad read). Never guessed.</param>
public sealed record BufferSensorReading(string LocationCode, string PlcId, string Address, bool? Occupied, PointQuality Quality, DateTimeOffset? ReadAt);

public interface IBufferSensorSource
{
    IReadOnlyList<BufferSensorReading> Readings();
}

public enum BufferCheck { Match = 1, Mismatch = 2, Unknown = 3, Skipped = 4 }

/// <summary>The rule: the stock decides; the sensor only confirms or contradicts it. Pure, no I/O.</summary>
public static class BufferReconcile
{
    /// <param name="racks">Racks the stock of WCS records at the Buffer.</param>
    /// <param name="busy">An order or reservation is moving a rack to or from the Buffer right now (the sensor changes during a pick or a drop).</param>
    /// <param name="sensor">The sensor value; null = unknown.</param>
    public static BufferCheck Evaluate(int racks, bool busy, bool? sensor)
    {
        if (sensor is null) return BufferCheck.Unknown;
        if (busy) return BufferCheck.Skipped;
        return (racks > 0) == sensor.Value ? BufferCheck.Match : BufferCheck.Mismatch;
    }
}

/// <summary>Where a Buffer stands for the comparison (read from the stock).</summary>
public sealed record BufferState(string Code, Guid LocationId, string Name, int Racks, bool Busy, bool ReconciliationRequired);

public interface IBufferSensorStore
{
    Task<IReadOnlyList<BufferSensor>> ListAsync(CancellationToken ct = default);
    Task<BufferSensor?> GetAsync(string locationCode, CancellationToken ct = default);
    void Add(BufferSensor sensor);
    /// <summary>The Buffer locations with their stock and whether work is moving a rack to or from them.</summary>
    Task<IReadOnlyList<BufferState>> StatesAsync(CancellationToken ct = default);
    Task<IReadOnlyList<BufferMismatch>> MismatchesAsync(int take, CancellationToken ct = default);
    Task<BufferMismatch?> OpenMismatchAsync(string locationCode, CancellationToken ct = default);
    Task<BufferMismatch?> GetMismatchAsync(Guid id, CancellationToken ct = default);
    void Add(BufferMismatch mismatch);
    Task SetReconciliationAsync(string locationCode, bool required, DateTimeOffset now, CancellationToken ct = default);
}

public sealed record BufferSensorView(string LocationCode, string Name, string? PlcId, string? Address, bool Enabled, string DefaultAddress,
    int Racks, bool InventoryOccupied, bool? SensorOccupied, string Quality, DateTimeOffset? ReadAt, string Check, bool ReconciliationRequired, bool Busy, string? UpdatedBy, DateTimeOffset? UpdatedAt);

public sealed record BufferMismatchView(Guid Id, string LocationCode, bool InventoryOccupied, bool SensorOccupied, int RackCount, DateTimeOffset DetectedAt,
    string Status, DateTimeOffset? ResolvedAt, string? ResolvedBy, string? Note);

public sealed record BufferSensorUpdate(string? PlcId, string? Address, bool Enabled);

/// <summary>
/// CR-142 (project owner 2026-12-07): the sensor bit of a Buffer is compared with the stock of WCS. It never changes the stock and never writes the PLC.
/// A difference that lasts is recorded as a request to reconcile (history) and the Buffer waits for an Admin; an unknown sensor (PLC link down) is not a difference.
/// </summary>
public sealed class BufferSensorService(IBufferSensorStore store, ILocationRepository locations, IPlcConfigRepository plcs, IPlcRuntime runtime, IBufferSensorSource source,
    IUnitOfWork uow, IClock clock, IOptions<BufferSensorOptions> options, ILogger<BufferSensorService> logger)
{
    /// <summary>The starting addresses of the project owner (2026-12-07), shown as the default of each Buffer.</summary>
    public static readonly IReadOnlyDictionary<string, string> DefaultAddresses = new Dictionary<string, string> { ["P1"] = "M9323", ["P2"] = "M9322", ["P3"] = "M9321", ["P4"] = "M9320" };

    private static readonly ConcurrentDictionary<string, DateTimeOffset> Since = new();   // per Buffer: when the current difference began
    private static readonly ConcurrentDictionary<string, DateTimeOffset> MatchSince = new();   // CR-147: per Buffer with an open request: when the agreement began

    // ------------------------------------------------------------------------------------------------------------ view
    public async Task<IReadOnlyList<BufferSensorView>> ListAsync(CancellationToken ct = default)
    {
        var states = await store.StatesAsync(ct);
        var sensors = (await store.ListAsync(ct)).ToDictionary(s => s.LocationCode);
        var readings = source.Readings().ToDictionary(r => r.LocationCode);
        var list = new List<BufferSensorView>();
        foreach (var st in states.OrderBy(s => s.Code, StringComparer.Ordinal))
        {
            sensors.TryGetValue(st.Code, out var s);
            readings.TryGetValue(st.Code, out var r);
            var check = r is null ? BufferCheck.Unknown : BufferReconcile.Evaluate(st.Racks, st.Busy, r.Occupied);
            list.Add(new BufferSensorView(st.Code, st.Name, s?.PlcId, s?.Address ?? DefaultAddresses.GetValueOrDefault(st.Code), s?.Enabled ?? false, DefaultAddresses.GetValueOrDefault(st.Code, ""),
                st.Racks, st.Racks > 0, r?.Occupied, (r?.Quality ?? PointQuality.NotConfigured).ToString(), r?.ReadAt, check.ToString(), st.ReconciliationRequired, st.Busy, s?.UpdatedBy, s?.UpdatedAt));
        }
        return list;
    }

    public async Task<IReadOnlyList<BufferMismatchView>> MismatchesAsync(int take, CancellationToken ct = default) =>
        (await store.MismatchesAsync(Math.Clamp(take, 1, 500), ct)).Select(m => new BufferMismatchView(m.Id, m.LocationCode, m.InventoryOccupied, m.SensorOccupied, m.RackCount, m.DetectedAt,
            m.Status.ToString(), m.ResolvedAt, m.ResolvedBy, m.Note)).ToList();

    // ------------------------------------------------------------------------------------------------------------ configuration
    /// <summary>Admin: chooses the PLC and the bit of a Buffer. Read only: the point is never written. The address is checked like any IO address and may not be one an IO point of the same PLC already uses.</summary>
    public async Task<BufferSensorView> ConfigureAsync(string locationCode, BufferSensorUpdate update, string user, CancellationToken ct = default)
    {
        var loc = await locations.GetByCodeAsync(locationCode, ct) ?? throw AppException.NotFound("LOCATION_NOT_FOUND", $"Location '{locationCode}' not found.");
        if (loc.Type != LocationType.Buffer) throw AppException.Rejected("BUFFER_SENSOR_NOT_A_BUFFER", $"{loc.Code} is not a Buffer: only a Buffer has a rack sensor.");
        var plcId = string.IsNullOrWhiteSpace(update.PlcId) ? null : update.PlcId.Trim();
        var address = string.IsNullOrWhiteSpace(update.Address) ? null : update.Address.Trim().ToUpperInvariant();
        if (update.Enabled && (plcId is null || address is null)) throw AppException.Rejected("BUFFER_SENSOR_INCOMPLETE", "Choose the PLC and the bit before switching the sensor on.");

        string? previousPlc = null;
        await uow.ExecuteAsync(async token =>
        {
            if (plcId is not null)
            {
                var plc = await plcs.GetConnectionAsync(plcId, token) ?? throw AppException.NotFound("PLC_NOT_FOUND", $"PLC '{plcId}' not found.");
                if (address is not null)
                {
                    var bases = new AddressBases(plc.XyAddressBase, plc.WAddressBase);
                    var issue = AddressValidator.ValidateOne(new PointSpec(Guid.Empty, "BUFFER", "BufferSensor-" + loc.Code, PlcDataType.Bool, address, null, PlcSignalDirection.PlcToSoftware), bases);
                    if (issue is not null) throw AppException.Rejected("BUFFER_SENSOR_ADDRESS", issue.Message);
                    var parsed = DeviceAddress.Parse(address, bases).Address!.Value;
                    foreach (var p in await plcs.ListPointsAsync(plcId, null, token))
                        if (!string.IsNullOrWhiteSpace(p.ActualAddress) && DeviceAddress.TryParse(p.ActualAddress, bases, out var other) && other.Device == parsed.Device && other.Number == parsed.Number)
                            throw AppException.Rejected("BUFFER_SENSOR_ADDRESS_IN_USE", $"{address} is already the address of the IO point {p.StationId}/{p.SignalName}.");
                    foreach (var o in await store.ListAsync(token))
                        if (o.LocationCode != loc.Code && o.PlcId == plcId && string.Equals(o.Address, address, StringComparison.OrdinalIgnoreCase))
                            throw AppException.Rejected("BUFFER_SENSOR_ADDRESS_IN_USE", $"{address} is already the sensor of {o.LocationCode}.");
                }
            }
            var s = await store.GetAsync(loc.Code, token);
            if (s is null) { s = new BufferSensor(loc.Code, plcId, address, update.Enabled, clock.UtcNow); store.Add(s); }
            else previousPlc = s.PlcId;
            s.Configure(plcId, address, update.Enabled, user, clock.UtcNow);
            return true;
        }, ct);

        foreach (var id in new[] { previousPlc, plcId }.Where(x => x is not null).Distinct()) await runtime.ReloadPlcAsync(id!, ct);   // only the affected PLC workers are rebuilt
        logger.LogInformation("Buffer sensor of {Location} set by {User}: PLC {Plc}, bit {Address}, enabled {Enabled}. {EventCode}", loc.Code, user, plcId, address, update.Enabled, "BUFFER_SENSOR_CONFIGURED");
        return (await ListAsync(ct)).First(v => v.LocationCode == loc.Code);
    }

    // ------------------------------------------------------------------------------------------------------------ comparison
    /// <summary>One pass of the comparison. Returns how many new requests to reconcile were recorded.</summary>
    public async Task<int> EvaluateAsync(CancellationToken ct = default)
    {
        var o = options.Value;
        if (!o.Enabled) return 0;
        var readings = source.Readings().ToDictionary(r => r.LocationCode);
        if (readings.Count == 0) { Since.Clear(); MatchSince.Clear(); return 0; }
        var states = await store.StatesAsync(ct);
        var now = clock.UtcNow;
        var recorded = 0;
        foreach (var st in states)
        {
            if (!readings.TryGetValue(st.Code, out var r)) { Since.TryRemove(st.Code, out _); MatchSince.TryRemove(st.Code, out _); continue; }
            var check = BufferReconcile.Evaluate(st.Racks, st.Busy, r.Occupied);
            if (check == BufferCheck.Match)
            {   // CR-147: the sensor and the stock agree again (a rack was added or removed in the stock, or the rack really is there): the request closes by itself once the agreement is stable
                Since.TryRemove(st.Code, out _);
                if (o.ClearStableSeconds < 0 || !st.ReconciliationRequired) { MatchSince.TryRemove(st.Code, out _); continue; }
                var agreed = MatchSince.GetOrAdd(st.Code, now);
                if ((now - agreed).TotalSeconds < o.ClearStableSeconds) continue;
                var closed = await uow.ExecuteAsync(async token =>
                {
                    if (await store.OpenMismatchAsync(st.Code, token) is not { } open) return false;   // a flag set for another reason stays as it is
                    open.Resolve("system", "Automatic: the sensor agrees with the stock", now);
                    await store.SetReconciliationAsync(st.Code, false, now, token);
                    return true;
                }, ct);
                MatchSince.TryRemove(st.Code, out _);
                if (closed) logger.LogInformation("Buffer {Location}: the sensor agrees with the stock again for {Seconds} s. The request to reconcile is closed automatically and the Buffer is released. {EventCode}", st.Code, (int)(now - agreed).TotalSeconds, "BUFFER_SENSOR_AUTO_RESOLVED");
                continue;
            }
            MatchSince.TryRemove(st.Code, out _);
            if (check != BufferCheck.Mismatch) { Since.TryRemove(st.Code, out _); continue; }
            var first = Since.GetOrAdd(st.Code, now);
            if ((now - first).TotalSeconds < Math.Max(0, o.StableSeconds)) continue;

            var made = await uow.ExecuteAsync(async token =>
            {
                if (await store.OpenMismatchAsync(st.Code, token) is not null) return false;   // already requested: one open request per Buffer
                store.Add(new BufferMismatch(st.Code, st.Racks > 0, r.Occupied == true, st.Racks, now));
                if (o.BlockOnMismatch) await store.SetReconciliationAsync(st.Code, true, now, token);
                return true;
            }, ct);
            if (!made) continue;
            recorded++;
            logger.LogWarning("Buffer {Location}: the stock says {Inventory} but the sensor says {Sensor} for {Seconds} s. A reconciliation is requested; the stock is not changed. {EventCode}",
                st.Code, st.Racks > 0 ? "a rack is there" : "empty", r.Occupied == true ? "a rack is there" : "empty", (int)(now - first).TotalSeconds, "BUFFER_SENSOR_MISMATCH");
        }
        return recorded;
    }

    /// <summary>Admin: the difference was looked at on site. The Buffer is released only when the sensor now agrees with the stock; otherwise the request stays open.</summary>
    public async Task<BufferMismatchView> ResolveAsync(Guid id, string user, string? note, CancellationToken ct = default)
    {
        var m = await store.GetMismatchAsync(id, ct) ?? throw AppException.NotFound("BUFFER_MISMATCH_NOT_FOUND", "Reconciliation request not found.");
        if (m.Status == BufferMismatchStatus.Open)
        {
            var states = await store.StatesAsync(ct);
            var st = states.FirstOrDefault(s => s.Code == m.LocationCode);
            var r = source.Readings().FirstOrDefault(x => x.LocationCode == m.LocationCode);
            if (r is not null && st is not null && BufferReconcile.Evaluate(st.Racks, st.Busy, r.Occupied) == BufferCheck.Mismatch)
                throw AppException.Conflict("BUFFER_MISMATCH_STILL_OPEN", $"{m.LocationCode}: the sensor still disagrees with the stock. Correct the stock or the rack on site first.");
            await uow.ExecuteAsync(async token =>
            {
                var again = await store.GetMismatchAsync(id, token) ?? throw AppException.NotFound("BUFFER_MISMATCH_NOT_FOUND", "Reconciliation request not found.");
                again.Resolve(user, note, clock.UtcNow);
                await store.SetReconciliationAsync(again.LocationCode, false, clock.UtcNow, token);   // one open request per Buffer, so this releases it
                return true;
            }, ct);
            Since.TryRemove(m.LocationCode, out _);
        }
        return (await MismatchesAsync(500, ct)).First(x => x.Id == id);
    }
}
