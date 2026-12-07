using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using WCS.Application.Abstractions;
using WCS.Domain.Plc;

namespace WCS.Application.Plc;

/// <summary>
/// CR-016: besides the effective mode, WHICH write conditions are met - so the UI can say what is missing instead of hiding the write function. Only booleans and the NAMES of the missing
/// deployment settings are returned; the engineer approval reference itself is never exposed.
/// </summary>
public sealed record PlcRuntimeInfo(string Mode, string EffectiveMode, bool AllowLiveConnection, bool WriteEnabled, bool WriteKeysComplete, bool Running, IReadOnlyList<string> Notes,
    IReadOnlyList<string>? MissingWriteKeys = null);

public interface IPlcRuntime
{
    PlcRuntimeInfo Info();
    bool Running { get; }
    IReadOnlyList<PlcWorkerStatus> Workers(bool admin);
    IReadOnlyList<StationSnapshot> Stations(bool admin);
    StationSnapshot? Station(string stationId, bool admin);
    StationIoHandler? Handler(string stationId);
    PlcWorker? Worker(string plcId);
    Task StartAsync(CancellationToken ct = default);
    Task StopAsync();
    /// <summary>Rebuilds one PLC's worker from the database (after a configuration change). Other PLCs keep running untouched.</summary>
    Task ReloadPlcAsync(string plcId, CancellationToken ct = default);
    Task<WriteResult> WriteAsync(string plcId, string stationId, string signal, PointValue value, string actor, CancellationToken ct = default, bool handshake = false);
    /// <summary>CR-020: reads ONE point from the PLC now (through the PLC's own worker/connection) and updates the station handler. Never writes.</summary>
    Task<ReadResult> ReadNowAsync(string plcId, string stationId, string signal, CancellationToken ct = default);
}

/// <summary>Controls of the in-memory simulator (act as "the PLC side"). Only meaningful in Simulator mode.</summary>
public interface ISimulatorControl
{
    void SetValue(string plcId, string stationId, string signal, PointValue value);
    void SetPlcOnline(string plcId, bool online);
    bool IsPlcOnline(string plcId);
    void SetStationFault(string plcId, string stationId, bool failing);
}

/// <summary>
/// Supervisor of the 4 PLC workers. Builds them from the database, applies the three-mode safety model (SIMULATOR / REAL_READ_ONLY /
/// REAL_READ_WRITE) and exposes snapshots. A real connection is opened only when BOTH the deployment guard and the Admin switch allow it.
/// </summary>
public sealed class PlcRuntime(IServiceScopeFactory scopes, IOptions<PlcRuntimeOptions> options, IPlcEndpointFactory factory, IPlcEvents events, IClock clock,
    ILogger<PlcRuntime> logger, IPlcWriteAudit? writeAudit = null) : IPlcRuntime, IBufferSensorSource
{
    private readonly ConcurrentDictionary<string, PlcWorker> _workers = new();
    private readonly SemaphoreSlim _sync = new(1, 1);
    private volatile bool _running;
    private PlcRuntimeOptions Options => options.Value;

    public bool Running => _running;

    public PlcRuntimeInfo Info()
    {
        var o = Options; var notes = new List<string>();
        var effective = WritePolicy.EffectiveMode(o);
        if (o.Mode != PlcRuntimeMode.Simulator && !o.AllowLiveConnection) notes.Add("[LIVE_CONNECTION_DISABLED] Plc:AllowLiveConnection = false: không mở socket tới PLC thật.");
        if (o.Mode == PlcRuntimeMode.RealReadWrite && effective != PlcRuntimeMode.RealReadWrite)
            notes.Add("[WRITE_KEYS_MISSING] REAL_READ_WRITE đã được yêu cầu nhưng thiếu khóa ghi (AllowLiveConnection, Write.Enabled): hệ thống chạy REAL_READ_ONLY.");
        // CR-125: no deployment declaration of write points any more (Plc:Write:AllowList is ignored): the Admin write approval of each point decides
        if (o.Mode == PlcRuntimeMode.Simulator) notes.Add("[SIMULATOR_MODE] Chế độ mô phỏng: không có kết nối nào tới PLC vật lý.");
        return new PlcRuntimeInfo(o.Mode.ToString(), effective.ToString(), o.AllowLiveConnection, o.Write.Enabled, WritePolicy.WriteKeysComplete(o), _running, notes, WritePolicy.MissingWriteKeys(o));
    }

    public IReadOnlyList<PlcWorkerStatus> Workers(bool admin) => _workers.Values.OrderBy(w => w.PlcId).Select(w => w.Status(admin)).ToList();
    public IReadOnlyList<StationSnapshot> Stations(bool admin) => _workers.Values.OrderBy(w => w.PlcId).SelectMany(w => w.Stations).Select(s => s.Snapshot(admin)).ToList();
    public StationSnapshot? Station(string stationId, bool admin) => Handler(stationId)?.Snapshot(admin);
    public StationIoHandler? Handler(string stationId) => _workers.Values.SelectMany(w => w.Stations).FirstOrDefault(s => s.StationId == stationId);
    public PlcWorker? Worker(string plcId) => _workers.GetValueOrDefault(plcId);

    /// <summary>CR-142: the latest Buffer sensor values of every PLC worker (unknown where the link is down).</summary>
    public IReadOnlyList<BufferSensorReading> Readings() => _workers.Values.SelectMany(w => w.BufferReadings()).ToList();

    public async Task StartAsync(CancellationToken ct = default)
    {
        await _sync.WaitAsync(ct);
        try
        {
            if (_running) return;
            foreach (var w in await BuildAsync(null, ct)) { _workers[w.PlcId] = w; w.Start(); }
            _running = true;
            logger.LogInformation("PLC runtime started: {Count} workers, mode {Mode}", _workers.Count, Options.Mode);
            events.Log(PlcLogLevel.Info, null, null, "RUNTIME_START", $"PLC runtime started in mode {Info().EffectiveMode} with {_workers.Count} PLC workers. Requested mode {Options.Mode}; write settings missing: {(WritePolicy.MissingWriteKeys(Options) is { Count: > 0 } m ? string.Join(", ", m) : "none")}.",
                WCS.Application.Logging.LogArgs.Of(("mode", Info().EffectiveMode), ("workers", _workers.Count), ("requestedMode", Options.Mode.ToString()), ("missingWriteKeys", string.Join(",", WritePolicy.MissingWriteKeys(Options)))));
        }
        finally { _sync.Release(); }
    }

    public async Task StopAsync()
    {
        await _sync.WaitAsync();
        try
        {
            _running = false;
            foreach (var w in _workers.Values) await w.DisposeAsync();
            _workers.Clear();
        }
        finally { _sync.Release(); }
    }

    public async Task ReloadPlcAsync(string plcId, CancellationToken ct = default)
    {
        await _sync.WaitAsync(ct);
        try
        {
            if (!_running) return;
            if (_workers.TryRemove(plcId, out var old)) await old.DisposeAsync();
            foreach (var w in await BuildAsync(plcId, ct)) { _workers[w.PlcId] = w; w.Start(); }
            events.Log(PlcLogLevel.Info, plcId, null, "RELOAD", $"{plcId}: configuration reloaded.", WCS.Application.Logging.LogArgs.Of(("plc", plcId)));
        }
        finally { _sync.Release(); }
    }

    private async Task<List<PlcWorker>> BuildAsync(string? onlyPlc, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var repo = scope.ServiceProvider.GetRequiredService<IPlcConfigRepository>();
        var o = Options; var mode = WritePolicy.EffectiveMode(o);
        var stations = await repo.ListStationsAsync(ct);
        var catalog = scope.ServiceProvider.GetService<IPlcTemplateProvider>();
        var stored = await repo.ListPointsAsync(onlyPlc, null, ct);
        var bufferSensors = await LoadBufferSensorsAsync(scope.ServiceProvider, ct);   // CR-142
        var points = stored.Where(p => catalog?.IsCurrent(p.SignalName) ?? true).ToList();   // CR-046: rows of an earlier IO map are neither polled nor writable
        var result = new List<PlcWorker>();
        foreach (var c in (await repo.ListConnectionsAsync(ct)).Where(c => onlyPlc is null || c.Id == onlyPlc))
        {
            bool enabled; string? why = null;
            if (mode == PlcRuntimeMode.Simulator) enabled = true;
            else if (!o.AllowLiveConnection) { enabled = false; why = "[LIVE_CONNECTION_DISABLED] Chưa cho phép kết nối thật (Plc:AllowLiveConnection)."; }
            else if (!c.Enabled) { enabled = false; why = "[CONNECTION_NOT_ENABLED] Admin chưa bật kết nối PLC này."; }
            else enabled = true;

            var pollable = PlcPollablePolicy.Pollable(points.Where(p => p.PlcId == c.Id).ToList(), new AddressBases(c.XyAddressBase, c.WAddressBase));   // CR-012: valid address = readable
            var handlers = stations.Where(s => s.PlcId == c.Id && s.Enabled).OrderBy(s => s.Order).Select(s => new StationIoHandler(c.Id, s.Id,
                points.Where(p => p.StationId == s.Id).Select(p => new PointInfo(
                    new IoPointRef(p.Id, p.PlcId, p.StationId, p.SignalName, p.Direction, p.DataType, p.HasConfirmedAddress ? p.ActualAddress : null, p.WordLength, p.Encoding, p.WriteAllowed, p.Group, pollable.Contains(p.Id)),
                    p.Seq, p.Status)))).ToList();
            var cfg = new PlcEndpointConfig(c.Id, c.IpAddress, c.Port, c.Protocol, c.NetworkNumber, c.PcNumber, c.ModuleIoNumber, c.PlcStationNumber, c.MonitoringTimer, c.TimeoutMs, c.PollingIntervalMs,
                c.ConnectTimeoutMs, c.ReadTimeoutMs, c.WriteTimeoutMs, c.XyAddressBase, c.WAddressBase);
            result.Add(new PlcWorker(c.Id, c.Name, mode, o, cfg, enabled, why, handlers, factory, events, clock,
                new PlcHeartbeatSetting(c.HeartbeatEnabled, catalog?.PlcSignalAddress(c.Id, "HeartBit")),   // CR-136
                bufferSensors.Where(b => b.PlcId == c.Id).Select(b => new BufferSensorPoint(b.LocationCode, b.Address!)).ToList()));   // CR-142
            LogWriteGuardCheck(c.Id, mode, o, handlers);
            LogConfigSnapshot(c, cfg, mode, enabled, why, handlers);
        }
        return result;
    }

    /// <summary>CR-142: the Buffer sensors an Admin has set up (PLC and bit chosen, switched on). None when the feature is off.</summary>
    private static async Task<List<BufferSensor>> LoadBufferSensorsAsync(IServiceProvider sp, CancellationToken ct)
    {
        if (sp.GetService<IOptions<BufferSensorOptions>>()?.Value.Enabled == false) return [];
        var store = sp.GetService<IBufferSensorStore>();
        return store is null ? [] : (await store.ListAsync(ct)).Where(s => s.IsReadable).ToList();
    }

    /// <summary>One structured line per PLC at start and at every reload: what is configured and why a connection will (not) be attempted. Contains no secret.</summary>
    private void LogConfigSnapshot(WCS.Domain.Plc.PlcConnection c, PlcEndpointConfig cfg, PlcRuntimeMode mode, bool enabled, string? why, IReadOnlyList<StationIoHandler> handlers)
    {
        try
        {
            var o = Options;
            var missing = c.MissingParameters();
            var (whyCode, _) = PlcDiag.Infer("DISABLED", why ?? "");
            var frame = (c.Protocol ?? "").Contains("3E", StringComparison.OrdinalIgnoreCase) ? "MC 3E" : (c.Protocol ?? "").Contains("4E", StringComparison.OrdinalIgnoreCase) ? "MC 4E" : null;
            var encoding = (c.Protocol ?? "").Contains("Binary", StringComparison.OrdinalIgnoreCase) ? "Binary" : (c.Protocol ?? "").Contains("Ascii", StringComparison.OrdinalIgnoreCase) ? "ASCII" : null;
            var points = handlers.SelectMany(h => h.Points).ToList();
            var willConnect = enabled && mode != PlcRuntimeMode.Simulator && missing.Count == 0;
            var reason = mode == PlcRuntimeMode.Simulator ? "simulator mode: no physical connection"
                : !o.AllowLiveConnection ? PlcDiagCodes.LiveConnectionDisabled : !c.Enabled ? PlcDiagCodes.ConnectionNotEnabled
                : missing.Count > 0 ? PlcDiagCodes.ConfigurationMissing : "connection will be attempted";
            events.Log(PlcLogLevel.Info, c.Id, null, "CONFIG_SNAPSHOT",
                $"{c.Id} ({c.Name}) {cfg.IpAddress}:{cfg.Port?.ToString() ?? "?"} protocol {c.Protocol ?? "?"}; adminEnabled={c.Enabled}; mode={mode}; allowLive={o.AllowLiveConnection}; {reason}.",
                PlcDiag.Args(missing.Count > 0 && whyCode is null && mode != PlcRuntimeMode.Simulator ? PlcDiagCodes.ConfigurationMissing : whyCode, PlcDiagStages.Config,
                    ("plcName", c.Name), ("ip", cfg.IpAddress), ("port", cfg.Port), ("protocol", c.Protocol), ("frame", frame), ("encoding", encoding),
                    ("networkNo", cfg.NetworkNumber), ("pcNo", cfg.PcNumber), ("moduleIoNo", cfg.ModuleIoNumber), ("stationNo", cfg.PlcStationNumber),
                    ("monitoringTimer", cfg.MonitoringTimer), ("timeoutMs", cfg.TimeoutMs), ("connectTimeoutMs", cfg.ConnectTimeoutMs), ("readTimeoutMs", cfg.ReadTimeoutMs),
                    ("writeTimeoutMs", cfg.WriteTimeoutMs), ("pollingIntervalMs", cfg.PollingIntervalMs), ("adminEnabled", c.Enabled), ("workerEnabled", enabled),
                    ("mode", Options.Mode.ToString()), ("effectiveMode", mode.ToString()), ("allowLiveConnection", o.AllowLiveConnection),
                    ("writeEnabled", o.Write.Enabled), ("writeKeysComplete", WritePolicy.WriteKeysComplete(o)), ("willAttemptConnection", willConnect), ("reason", reason),
                    ("missing", missing.Count == 0 ? null : string.Join(",", missing)), ("stations", handlers.Count), ("points", points.Count),
                    ("pollable", points.Count(p => p.Pollable)), ("hasAddress", points.Count(p => !string.IsNullOrWhiteSpace(p.Address)))));
        }
        catch (Exception) { /* diagnostics must never disturb start-up */ }
    }

    /// <summary>CR-125: says at start-up / reload which configured WCS -> PLC points sit on a register the PLC writes (they are always refused in a real mode). Reading is not touched.</summary>
    private void LogWriteGuardCheck(string plcId, PlcRuntimeMode mode, PlcRuntimeOptions o, IReadOnlyList<StationIoHandler> handlers)
    {
        if (mode == PlcRuntimeMode.Simulator) return;
        var all = handlers.SelectMany(h => h.Points).ToList();
        var refused = all.Where(p => p.Direction == PlcSignalDirection.SoftwareToPlc && !string.IsNullOrWhiteSpace(p.Address) && PlcWriteGuard.Check(p, all) is not null).ToList();
        if (refused.Count == 0) return;
        var sample = string.Join(", ", refused.Take(5).Select(p => $"{p.StationId}/{p.SignalName}={p.Address}"));
        events.Log(PlcLogLevel.Warning, plcId, null, "WRITE_INPUT_REGISTER_CHECK",
            $"{plcId}: {refused.Count} Software -> PLC point(s) on a register the PLC writes ({sample}). They are refused in a real mode; reading is unchanged.",
            WCS.Application.Logging.LogArgs.Of(("plc", plcId), ("count", refused.Count), ("sample", sample)));
    }

    public async Task<WriteResult> WriteAsync(string plcId, string stationId, string signal, PointValue value, string actor, CancellationToken ct = default, bool handshake = false)
    {
        var worker = Worker(plcId);
        var handler = worker?.Stations.FirstOrDefault(s => s.StationId == stationId);
        var point = handler?.Find(signal);
        // CR-044: every write decision in a real mode is audited (refused and authorized); the simulator is unchanged
        var audited = Options.Mode != PlcRuntimeMode.Simulator;
        PlcWriteAuditRecord Record(string action, bool denied, bool success, string? code) => new(action, denied, success, actor, plcId, stationId, signal, point?.Address, value.ToString(),
            WritePolicy.EffectiveMode(Options).ToString(), code, point?.Id);
        async Task<WriteResult> Refuse(string code, string? reason)
        {
            if (audited) await TryAuditAsync(Record("PLC_WRITE_DENIED", true, false, code));
            return new WriteResult(false, code, reason);
        }

        if (worker is null || handler is null || point is null) return await Refuse("NOT_FOUND", "IO point not found.");
        var decision = WritePolicy.Evaluate(Options, point, handshake);
        if (!decision.Allowed)
        {
            events.Log(PlcLogLevel.Warning, plcId, stationId, "WRITE_DENIED", $"{actor}: {stationId}/{signal} blocked ({decision.Code}).", PlcDiag.Args(PlcDiagCodes.WriteBlocked, PlcDiagStages.Write, ("actor", actor), ("station", stationId), ("signal", signal), ("code", decision.Code), ("blockedBy", decision.Code),
                ("mode", WritePolicy.EffectiveMode(Options).ToString()), ("address", point.Address)));
            return await Refuse(decision.Code!, decision.Reason);
        }
        // CR-014: the value is checked against the signal (type, 16-bit INT range, ASCII STRING length) before anything is queued
        var shape = WriteValueValidator.Check(point.DataType, point.WordLength, point.Encoding, value);
        if (!shape.Ok) return await Refuse(shape.Code!, shape.Message);
        // CR-044: the authorization is stored BEFORE anything is sent; without it nothing is sent
        if (audited && !await TryAuditAsync(Record("PLC_WRITE_AUTHORIZED", false, true, null)))
            return new WriteResult(false, PlcWriteGuard.AuditUnavailable, "The audit record could not be stored: the write was not sent.");

        var result = new WriteResult(false, "OUTCOME_UNKNOWN", null, IsAmbiguous: true);
        try { return result = await worker.EnqueueWriteAsync(point, value).WaitAsync(ct); }
        finally { if (audited) await TryAuditAsync(Record("PLC_WRITE_RESULT", false, result.Success, result.Code)); }
    }

    private async Task<bool> TryAuditAsync(PlcWriteAuditRecord record)
    {
        if (writeAudit is null) return false;
        try { await writeAudit.RecordAsync(record, CancellationToken.None); return true; }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "The audit record {Action} of a PLC write to {PlcId} {Station}/{Signal} could not be stored. {EventCode}", record.Action, record.PlcId, record.StationId, record.Signal, "PLC_WRITE_AUDIT_FAILED");
            return false;
        }
    }

    public async Task<ReadResult> ReadNowAsync(string plcId, string stationId, string signal, CancellationToken ct = default)
    {
        var worker = Worker(plcId);
        var handler = worker?.Stations.FirstOrDefault(s => s.StationId == stationId);
        var point = handler?.Find(signal);
        if (worker is null || handler is null || point is null) return new ReadResult(false, "NOT_FOUND", "IO point not found.");
        if (string.IsNullOrWhiteSpace(point.Address) || !point.Pollable) return new ReadResult(false, "NOT_CONFIGURED", "The IO has no valid address: nothing is read.");
        return await worker.EnqueueReadAsync(handler, point).WaitAsync(ct);
    }
}
