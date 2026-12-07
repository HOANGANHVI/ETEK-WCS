using System.Threading.Channels;
using WCS.Application.Abstractions;
using WCS.Domain.Plc;

namespace WCS.Application.Plc;

/// <summary>Fire-and-forget sink for diagnostics (persisted + pushed to Admin) and realtime events. Never blocks a PLC worker.</summary>
public interface IPlcEvents
{
    /// <param name="args">Parameters of the event (stored in the details JSON as <c>args</c>) so the UI can phrase the event in the user's language; <paramref name="message"/> stays the raw original text.</param>
    void Log(PlcLogLevel level, string? plcId, string? stationId, string eventName, string message, IReadOnlyDictionary<string, object?>? args = null);
    void Publish(string name, object payload, bool adminOnly = false);
}

/// <param name="IsAmbiguous">The request may have reached the PLC but no confirmation arrived (CR-003). The write was NOT retried; verify the value before acting.</param>
public sealed record WriteResult(bool Success, string? Code = null, string? Message = null, bool IsAmbiguous = false);

/// <summary>CR-136: the HeartBit setting of one PLC (Enabled = the Admin switch; Address = the IO map address of the PLC-level signal).</summary>
public sealed record PlcHeartbeatSetting(bool Enabled, string? Address);

/// <summary>CR-136: State = Off | Waiting (no link) | Running | Simulated | Blocked (a write lock is closed) | Failing (the write fails).</summary>
public sealed record PlcHeartbeatStatus(bool Enabled, string? Address, string State, string? Reason, bool Value, DateTimeOffset? LastWriteAt, long Writes, long Failures, string? LastError);

public sealed record PlcWorkerStatus(string PlcId, string Name, string State, string Mode, string? Reason, IReadOnlyList<string> MissingParameters, DateTimeOffset? LastPollAt,
    DateTimeOffset? LastSuccessAt, long Cycles, long Reconnects, int ConsecutiveFailures, int Stations, int TotalPoints, int ConfiguredPoints, int GoodPoints,
    string? IpAddress, string? LastError, PlcDiagnostics? Diagnostics, PlcHeartbeatStatus? Heartbeat = null);

/// <summary>
/// One worker per physical PLC. It is the ONLY user of its connection, so reads, writes and reconnects never overlap on the socket.
/// Each cycle: apply queued writes, read every station independently (a failing station never stops the others), publish changes.
/// A broken link is retried with back-off without affecting the other PLCs' workers.
/// </summary>
public sealed class PlcWorker : IAsyncDisposable
{
    private sealed record WriteRequest(IoPointRef Point, PointValue Value, TaskCompletionSource<WriteResult> Done);
    private sealed record ReadRequest(StationIoHandler Station, IoPointRef Point, TaskCompletionSource<ReadResult> Done);

    private readonly string _plcId, _name;
    private readonly PlcRuntimeMode _mode;
    private readonly PlcRuntimeOptions _options;
    private readonly PlcEndpointConfig _config;
    private readonly bool _enabled;
    private readonly string? _disabledReason;
    private readonly IReadOnlyList<StationIoHandler> _stations;
    private readonly IPlcEndpointFactory _factory;
    private readonly IPlcEvents _events;
    private readonly IClock _clock;
    private readonly Channel<WriteRequest> _writes = Channel.CreateUnbounded<WriteRequest>(new UnboundedChannelOptions { SingleReader = true });
    private readonly Channel<ReadRequest> _reads = Channel.CreateUnbounded<ReadRequest>(new UnboundedChannelOptions { SingleReader = true });
    private readonly Dictionary<Guid, Task<ReadResult>> _readsInFlight = [];      // CR-020: one pending on-demand read per point; further requests share it
    private readonly SemaphoreSlim _wake = new(0);
    private readonly object _gate = new();
    private readonly Dictionary<string, DateTimeOffset> _lastLogged = [];
    private CancellationTokenSource? _cts;
    private Task? _loop;
    private IPlcEndpoint? _endpoint;

    private EndpointState _state = EndpointState.Disconnected;
    private string? _reason, _lastError;
    private IReadOnlyList<string> _missing = [];
    private DateTimeOffset? _lastPoll, _lastSuccess;
    private long _cycles, _reconnects;
    private int _failures;
    private bool _everConnected;
    private DateTimeOffset? _lostAt;                                  // diagnostics: when the current outage began
    // CR-136: HeartBit. The worker owns the only connection, so the toggle never overlaps a read or another write.
    public static readonly TimeSpan HeartbeatInterval = TimeSpan.FromSeconds(1);
    private volatile PlcHeartbeatSetting _hb;
    private bool _hbValue;
    private DateTimeOffset? _hbLast, _hbLastWrite;
    private string _hbState = "Off", _hbLoggedState = "Off";
    private string? _hbReason, _hbError;
    private long _hbWrites, _hbFailures;
    // CR-142: the rack sensor bits of the Buffers on this PLC (read only). Unknown (null) while the link is down, until the next good read.
    private readonly IReadOnlyList<BufferSensorPoint> _bufferSensors;
    private readonly Dictionary<string, BufferSensorReading> _sensorReadings = [];
    private readonly Dictionary<string, int> _notApprovedLogged = [];   // diagnostics: last logged count of unpolled points per station (log on change only)

    public PlcWorker(string plcId, string name, PlcRuntimeMode mode, PlcRuntimeOptions options, PlcEndpointConfig config, bool enabled, string? disabledReason,
        IReadOnlyList<StationIoHandler> stations, IPlcEndpointFactory factory, IPlcEvents events, IClock clock, PlcHeartbeatSetting? heartbeat = null,
        IReadOnlyList<BufferSensorPoint>? bufferSensors = null)
    {
        _bufferSensors = bufferSensors ?? [];
        _hb = heartbeat ?? new PlcHeartbeatSetting(false, null);
        _plcId = plcId; _name = name; _mode = mode; _options = options; _config = config; _enabled = enabled; _disabledReason = disabledReason;
        _stations = stations; _factory = factory; _events = events; _clock = clock;
        if (stations.Any(s => s.PlcId != plcId)) throw new ArgumentException("a PLC worker only serves the stations of its own PLC");
        if (!enabled) { _state = EndpointState.Disabled; _reason = disabledReason; }
    }

    public string PlcId => _plcId;

    /// <summary>CR-142: the latest value of every Buffer sensor bit of this PLC; Occupied is null when it is not known.</summary>
    public IReadOnlyList<BufferSensorReading> BufferReadings()
    {
        lock (_gate)
            return _bufferSensors.Select(b => _sensorReadings.GetValueOrDefault(b.LocationCode) ?? new BufferSensorReading(b.LocationCode, _plcId, b.Address, null, PointQuality.Unknown, null)).ToList();
    }

    private void SetSensors(IEnumerable<BufferSensorReading> readings) { lock (_gate) foreach (var r in readings) _sensorReadings[r.LocationCode] = r; }

    private void MarkSensorsUnknown(PointQuality quality)
    {
        lock (_gate)
            foreach (var b in _bufferSensors) _sensorReadings[b.LocationCode] = new BufferSensorReading(b.LocationCode, _plcId, b.Address, null, quality, _sensorReadings.GetValueOrDefault(b.LocationCode)?.ReadAt);
    }

    /// <summary>CR-142: reads the sensor bits with the same driver and the same socket as the stations (no second channel). A failed read gives "unknown", never 0 or 1.</summary>
    private async Task ReadBufferSensorsAsync(CancellationToken ct)
    {
        if (_bufferSensors.Count == 0 || _endpoint is not { State: EndpointState.Connected }) return;
        var refs = _bufferSensors.Select(b => new IoPointRef(Guid.NewGuid(), _plcId, "BUFFER", "BufferSensor-" + b.LocationCode, PlcSignalDirection.PlcToSoftware, PlcDataType.Bool, b.Address, null, null, false, "BufferSensor")).ToList();
        try
        {
            var readings = await _endpoint.ReadStationAsync(refs, ct);
            var now = _clock.UtcNow;
            SetSensors(_bufferSensors.Select((b, i) =>
            {
                var r = readings[i];
                var good = (r.Quality is PointQuality.Good or PointQuality.Simulated) && r.Value?.Value is bool;
                return new BufferSensorReading(b.LocationCode, _plcId, b.Address, good ? (bool)r.Value!.Value : null, good ? r.Quality : PointQuality.Bad, good ? now : _sensorReadings.GetValueOrDefault(b.LocationCode)?.ReadAt);
            }).ToList());
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            MarkSensorsUnknown(PointQuality.Bad);
            LogLimited("BUFFER_SENSOR_READ", PlcLogLevel.Warning, null, $"Buffer sensors could not be read: {ex.Message}", WCS.Application.Logging.LogArgs.Of(("error", ex.Message)));
        }
    }
    public IReadOnlyList<StationIoHandler> Stations => _stations;

    public void Start()
    {
        _cts = new CancellationTokenSource();
        _loop = Task.Run(() => RunAsync(_cts.Token));
    }

    public async Task StopAsync()
    {
        _cts?.Cancel();
        _wake.Release();
        if (_loop is not null) { try { await _loop; } catch (OperationCanceledException) { /* stopping */ } }
        _writes.Writer.TryComplete(); _reads.Writer.TryComplete();
        while (_writes.Reader.TryRead(out var w)) w.Done.TrySetResult(new WriteResult(false, "STOPPED", "Kết nối PLC đã dừng."));
        while (_reads.Reader.TryRead(out var rr)) CompleteRead(rr, new ReadResult(false, "STOPPED", "The PLC connection is stopped."));
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync();
        if (_endpoint is not null) await _endpoint.DisposeAsync();
    }

    // -------------------------------------------------------------------------------------------------------------------- status
    public PlcWorkerStatus Status(bool admin)
    {
        lock (_gate)
        {
            var snaps = _stations.Select(s => s.Snapshot(false)).ToList();
            var diag = admin ? _endpoint?.Diagnostics : null;
            return new PlcWorkerStatus(_plcId, _name, _state.ToString(), _mode.ToString(), _reason, _missing, _lastPoll, _lastSuccess, _cycles, _reconnects, _failures,
                _stations.Count, snaps.Sum(s => s.Total), snaps.Sum(s => s.Configured), snaps.Sum(s => s.Good), admin ? _config.IpAddress : null, admin ? _lastError : null, diag,
                new PlcHeartbeatStatus(_hb.Enabled, _hb.Address, _hbState, _hbReason, _hbValue, _hbLastWrite, _hbWrites, _hbFailures, admin ? _hbError : null));
        }
    }

    private void SetState(EndpointState state, string? reason = null, string? error = null)
    {
        bool changed;
        lock (_gate) { changed = _state != state; _state = state; _reason = reason; if (error is not null) _lastError = error; }
        if (changed)
        {
            _events.Publish("PlcStatusChanged", new { plcId = _plcId, state = state.ToString(), mode = _mode.ToString(), reason });
            _events.Log(state is EndpointState.Faulted ? PlcLogLevel.Warning : PlcLogLevel.Info, _plcId, null, "STATE", $"{_plcId}: {state}{(reason is null ? "" : " - " + reason)}",
                WCS.Application.Logging.LogArgs.Of(("plc", _plcId), ("state", state.ToString()), ("reason", reason)));
        }
    }

    // -------------------------------------------------------------------------------------------------------------------- writes
    /// <summary>Queues a write. The worker executes writes in arrival order between read cycles; the policy check is done by the caller.</summary>
    public Task<WriteResult> EnqueueWriteAsync(IoPointRef point, PointValue value)
    {
        var tcs = new TaskCompletionSource<WriteResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_writes.Writer.TryWrite(new WriteRequest(point, value, tcs))) return Task.FromResult(new WriteResult(false, "STOPPED", "Kết nối PLC đã dừng."));
        _wake.Release();
        return tcs.Task;
    }

    // -------------------------------------------------------------------------------------------------------------------- on-demand reads (CR-020)
    /// <summary>
    /// Queues an immediate read of ONE point. It runs on this worker's single connection between cycles (same driver, same socket, no second channel); a request for a point that already has
    /// one pending shares that read, so repeated clicks never multiply PLC traffic. The handler is updated exactly like a polled value.
    /// </summary>
    public Task<ReadResult> EnqueueReadAsync(StationIoHandler station, IoPointRef point)
    {
        lock (_gate)
        {
            if (_readsInFlight.TryGetValue(point.Id, out var pending)) return pending;
            var tcs = new TaskCompletionSource<ReadResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (!_reads.Writer.TryWrite(new ReadRequest(station, point, tcs))) return Task.FromResult(new ReadResult(false, "STOPPED", "The PLC connection is stopped."));
            _readsInFlight[point.Id] = tcs.Task;
            _wake.Release();
            return tcs.Task;
        }
    }

    private void CompleteRead(ReadRequest r, ReadResult result)
    {
        lock (_gate) _readsInFlight.Remove(r.Point.Id);
        r.Done.TrySetResult(result);
    }

    private async Task DrainReadsAsync(CancellationToken ct)
    {
        while (_reads.Reader.TryRead(out var r))
        {
            if (_endpoint is null || _endpoint.State != EndpointState.Connected) { CompleteRead(r, new ReadResult(false, "NOT_CONNECTED", "The PLC is not connected.")); continue; }
            try
            {
                var readings = await _endpoint.ReadStationAsync([r.Point], ct);
                var changed = r.Station.Apply(readings, _clock.UtcNow, _mode == PlcRuntimeMode.Simulator);
                if (changed.Count > 0) _events.Publish("StationIoChanged", r.Station.Snapshot(false, changed));
                var x = readings[0];
                CompleteRead(r, x.Quality switch
                {
                    PointQuality.Good or PointQuality.Simulated => new ReadResult(true, null, null, x.Value),
                    PointQuality.NotConfigured => new ReadResult(false, "NOT_CONFIGURED", "The IO has no valid address: nothing is read."),
                    _ => new ReadResult(false, "READ_FAILED", x.Error ?? "Reading the PLC failed."),
                });
            }
            catch (OperationCanceledException) { CompleteRead(r, new ReadResult(false, "CANCELLED", "Cancelled.")); throw; }
            catch (Exception ex)
            {
                r.Station.Apply([new PointReading(r.Point.Id, null, PointQuality.Bad, ex.Message)], _clock.UtcNow, false);
                CompleteRead(r, new ReadResult(false, "READ_FAILED", ex.Message));
            }
        }
    }

    /// <summary>CR-080: a value read from the PLC changed. The heart beat toggles every second and is left out.</summary>
    private void LogValueChange(IoPointRef point, object before, object after, PointQuality quality)
    {
        if (point.SignalName.Contains("Heart", StringComparison.OrdinalIgnoreCase)) return;
        _events.Log(PlcLogLevel.Info, point.PlcId, point.StationId, "IO_VALUE_CHANGED", $"{point.SignalName}: {before} -> {after}",
            WCS.Application.Logging.LogArgs.Of(("signal", point.SignalName), ("address", point.Address), ("dataType", point.DataType.ToString()), ("before", before.ToString()), ("after", after.ToString()), ("quality", quality.ToString()),
                ("direction", point.Direction.ToString())));
    }

    /// <summary>CR-136: the Admin switch takes effect at once, without reconnecting the PLC.</summary>
    public void SetHeartbeatEnabled(bool enabled) { _hb = _hb with { Enabled = enabled }; _wake.Release(); }

    private void SetHeartbeat(string state, string? reason, string? error = null)
    {
        bool changed;
        lock (_gate) { changed = _hbLoggedState != state; _hbState = state; _hbReason = reason; if (error is not null) _hbError = error; _hbLoggedState = state; }
        if (changed)
            _events.Log(state is "Failing" or "Blocked" ? PlcLogLevel.Warning : PlcLogLevel.Info, _plcId, null, "HEARTBEAT_STATE", $"{_plcId} HeartBit: {state}{(reason is null ? "" : " - " + reason)}",
                WCS.Application.Logging.LogArgs.Of(("plc", _plcId), ("state", state), ("reason", reason), ("address", _hb.Address)));
    }

    /// <summary>
    /// CR-136 (project owner 2026-12-06, IO map of 22/11/2026: HeartBit, SW -> PLC, on/off every 1 s, the PLC times out after 10 s): toggles the bit once a second while the link is up and the Admin switch is on.
    /// It is a PLC-level signal, so it has no station point: it is written only here, only with the Admin switch of the PLC (CR-137: no deployment / .env key is needed), only at the address of the IO map, and never at a register
    /// a PLC -> WCS point of this PLC uses. A failed write is counted and shown; it is not queued or repeated faster than the cycle.
    /// </summary>
    private async Task HeartbeatAsync(CancellationToken ct)
    {
        if (!_hb.Enabled) { SetHeartbeat("Off", null); return; }
        if (_endpoint is not { State: EndpointState.Connected }) { SetHeartbeat("Waiting", "The PLC link is down."); return; }
        var now = _clock.UtcNow;
        if (_hbLast is { } last && now - last < HeartbeatInterval) return;
        _hbLast = now;
        var next = !_hbValue;
        if (_mode == PlcRuntimeMode.Simulator) { lock (_gate) { _hbValue = next; _hbLastWrite = now; } SetHeartbeat("Simulated", "Simulator: no register is written."); return; }
        if (string.IsNullOrWhiteSpace(_hb.Address)) { SetHeartbeat("Blocked", "NO_ADDRESS: the IO map has no HeartBit address for this PLC."); return; }
        var point = new IoPointRef(Guid.Empty, _plcId, "PLC", "HeartBit", PlcSignalDirection.SoftwareToPlc, PlcDataType.Bool, _hb.Address, null, null, true, "Heartbeat");
        if (PlcWriteGuard.Check(point, _stations.SelectMany(s => s.Points)) is { } guard) { SetHeartbeat("Blocked", $"{guard.Code}: {guard.Reason}"); return; }
        try
        {
            await _endpoint.WritePointAsync(point, PointValue.OfBool(next), ct);
            lock (_gate) { _hbValue = next; _hbLastWrite = now; _hbWrites++; }
            SetHeartbeat("Running", null);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {   // an ambiguous write closes the link (the main loop reconnects); the toggle is not repeated within the second
            lock (_gate) _hbFailures++;
            SetHeartbeat("Failing", ex.Message, ex.Message);
        }
    }

    private async Task DrainWritesAsync(CancellationToken ct)
    {
        await HeartbeatAsync(ct);
        while (_writes.Reader.TryRead(out var w))
        {
            if (_endpoint is null || _endpoint.State != EndpointState.Connected) { w.Done.TrySetResult(new WriteResult(false, "NOT_CONNECTED", "PLC chưa kết nối; lệnh ghi không được xếp hàng chờ.")); continue; }
            if (_mode != PlcRuntimeMode.Simulator && RealWriteRefusal(w.Point) is { } refusal)
            {   // CR-044: second lock at the connection itself: only a point of this worker, exactly as configured, that the policy allows - never an address supplied by a caller
                _events.Log(PlcLogLevel.Warning, _plcId, w.Point.StationId, "WRITE_DENIED", $"worker: {w.Point.StationId}/{w.Point.SignalName} blocked ({refusal.Code}).",
                    PlcDiag.Args(PlcDiagCodes.WriteBlocked, PlcDiagStages.Write, ("actor", "worker"), ("station", w.Point.StationId), ("signal", w.Point.SignalName), ("code", refusal.Code), ("blockedBy", refusal.Code), ("mode", _mode.ToString()), ("address", w.Point.Address)));
                w.Done.TrySetResult(refusal); continue;
            }
            try
            {
                await _endpoint.WritePointAsync(w.Point, w.Value, ct);
                _events.Log(PlcLogLevel.Info, _plcId, w.Point.StationId, "WRITE", $"{w.Point.StationId}/{w.Point.SignalName} = {w.Value}",
                    WCS.Application.Logging.LogArgs.Of(("station", w.Point.StationId), ("signal", w.Point.SignalName), ("value", w.Value.ToString())));
                w.Done.TrySetResult(new WriteResult(true));
            }
            catch (PlcWriteAmbiguousException ex)
            {
                // Never retried: the PLC may already have executed it. The link was closed by the driver; the main loop reconnects.
                _events.Log(PlcLogLevel.Error, _plcId, w.Point.StationId, "WRITE_AMBIGUOUS", $"{w.Point.StationId}/{w.Point.SignalName}: {ex.Message} Not retried automatically; read the value back to confirm.",
                    PlcDiag.From(PlcDiagClassifier.Classify(ex, PlcDiagStages.Write, PlcDiagCodes.WriteFailed), ("station", w.Point.StationId), ("signal", w.Point.SignalName), ("error", ex.Message)));
                w.Done.TrySetResult(new WriteResult(false, "WRITE_AMBIGUOUS", ex.Message, IsAmbiguous: true));
            }
            catch (OperationCanceledException) { w.Done.TrySetResult(new WriteResult(false, "CANCELLED", "Đã hủy.")); throw; }
            catch (Exception ex)
            {
                _events.Log(PlcLogLevel.Error, _plcId, w.Point.StationId, "WRITE_FAILED", $"{w.Point.StationId}/{w.Point.SignalName}: {ex.Message}",
                    PlcDiag.From(PlcDiagClassifier.Classify(ex, PlcDiagStages.Write, PlcDiagCodes.WriteFailed), ("station", w.Point.StationId), ("signal", w.Point.SignalName), ("error", ex.Message)));
                w.Done.TrySetResult(new WriteResult(false, "WRITE_FAILED", ex.Message));
            }
        }
    }

    private WriteResult? RealWriteRefusal(IoPointRef point)
    {
        if (!_stations.Any(s => s.Points.Contains(point))) return new WriteResult(false, PlcWriteGuard.UnknownPoint, "The point does not match the configuration of this connection.");
        var decision = WritePolicy.Evaluate(_options, point);
        return decision.Allowed ? null : new WriteResult(false, decision.Code, decision.Reason);
    }

    // -------------------------------------------------------------------------------------------------------------------- main loop
    private async Task RunAsync(CancellationToken ct)
    {
        var backoff = _options.ReconnectInitialDelayMs;
        try
        {
            if (!_enabled)
            {
                _events.Log(PlcLogLevel.Info, _plcId, null, "DISABLED", _disabledReason ?? "disabled", DisabledArgs());
                MarkAllDisconnected(null);
                while (!ct.IsCancellationRequested) { FailPendingWrites("DISABLED", _disabledReason ?? "Kết nối PLC đang tắt."); await _wake.WaitAsync(TimeSpan.FromMilliseconds(500), ct); }
                return;
            }
            while (!ct.IsCancellationRequested)
            {
                if (_endpoint is null)
                {
                    try { _endpoint = _factory.Create(_mode, _config); }
                    catch (NeedsConfigurationException nc)
                    {
                        lock (_gate) _missing = nc.Missing;
                        SetState(EndpointState.NeedsConfiguration, "[PLC_PARAMS_MISSING] " + string.Join(", ", nc.Missing));
                        MarkAllDisconnected(null);
                        LogLimited("CONFIG_MISSING", PlcLogLevel.Warning, null, $"Connection parameters missing: {string.Join(", ", nc.Missing)}. No connection is attempted.",
                            PlcDiag.Args(PlcDiagCodes.ConfigurationMissing, PlcDiagStages.Config, ("missing", string.Join(",", nc.Missing)), ("ip", _config.IpAddress), ("port", _config.Port)));
                        FailPendingWrites("NEEDS_CONFIGURATION", nc.Message);
                        await _wake.WaitAsync(TimeSpan.FromSeconds(1), ct);
                        continue;
                    }
                }
                if (_endpoint.State != EndpointState.Connected)
                {
                    if (_state != EndpointState.Faulted) SetState(EndpointState.Connecting);   // while retrying a dead link stay Faulted (no flapping, no log flood)
                    var connectSw = System.Diagnostics.Stopwatch.StartNew();
                    try
                    {
                        await _endpoint.ConnectAsync(ct);
                        var wasRecovery = _everConnected || _failures > 0; var priorFailures = _failures; var lostAt = _lostAt;
                        if (_everConnected) lock (_gate) _reconnects++;
                        _everConnected = true; backoff = _options.ReconnectInitialDelayMs;
                        lock (_gate) _failures = 0;
                        _lostAt = null; _notApprovedLogged.Clear();
                        SetState(EndpointState.Connected);
                        LogTcpConnected(connectSw.ElapsedMilliseconds, priorFailures, lostAt, wasRecovery);
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                    catch (Exception ex)
                    {
                        lock (_gate) _failures++;
                        _lostAt ??= _clock.UtcNow;
                        SetState(EndpointState.Faulted, "[PLC_CONNECT_FAILED] Không kết nối được tới PLC.", ex.Message);
                        MarkAllDisconnected(ex.Message);
                        FailPendingWrites("NOT_CONNECTED", "PLC chưa kết nối.");
                        LogLimited("CONNECT_FAILED", PlcLogLevel.Warning, null, $"Connection failed: {ex.Message}. Retrying in {backoff} ms.",
                            ConnectFailedArgs(ex, connectSw.ElapsedMilliseconds, backoff));
                        await _wake.WaitAsync(TimeSpan.FromMilliseconds(backoff), ct);
                        backoff = Math.Min(backoff * 2, _options.ReconnectMaxDelayMs);
                        continue;
                    }
                }

                await DrainWritesAsync(ct);
                await DrainReadsAsync(ct);
                var linkLost = false;
                foreach (var station in _stations)
                {
                    ct.ThrowIfCancellationRequested();
                    try
                    {
                        var readings = await _endpoint.ReadStationAsync(station.Points, ct);
                        var changed = station.Apply(readings, _clock.UtcNow, _mode == PlcRuntimeMode.Simulator, LogValueChange);
                        if (changed.Count > 0) _events.Publish("StationIoChanged", station.Snapshot(false, changed));
                        if (readings.Any(r => r.Quality is PointQuality.Good or PointQuality.Simulated)) lock (_gate) _lastSuccess = _clock.UtcNow;
                        var bad = readings.Count(r => r.Quality == PointQuality.Bad);
                        if (bad > 0) LogLimited("READ_BAD_" + station.StationId, PlcLogLevel.Warning, station.StationId, $"{bad} IO point(s) failed to read: {readings.First(r => r.Quality == PointQuality.Bad).Error}",
                            ReadBadArgs(readings, bad));
                        if (_mode != PlcRuntimeMode.Simulator) LogNotApprovedOnChange(station, readings);
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                    catch (Exception ex)
                    {
                        // A failure inside one station must not stop the others.
                        station.Apply(station.Points.Select(p => new PointReading(p.Id, null, (p.Address is null || !p.Pollable) && _mode != PlcRuntimeMode.Simulator ? PointQuality.NotConfigured : PointQuality.Bad, ex.Message)).ToList(), _clock.UtcNow, false);
                        LogLimited("STATION_ERROR_" + station.StationId, PlcLogLevel.Error, station.StationId, $"Station processing error: {ex.Message}",
                            PlcDiag.From(PlcDiagClassifier.Classify(ex, PlcDiagStages.Read, PlcDiagCodes.ReadFailed), ("error", ex.Message), ("exception", ex.GetType().Name)));
                    }
                    if (_endpoint.State != EndpointState.Connected) { linkLost = true; break; }
                    await DrainWritesAsync(ct);
                    await DrainReadsAsync(ct);
                }
                if (!linkLost) await ReadBufferSensorsAsync(ct);   // CR-142
                lock (_gate) { _cycles++; _lastPoll = _clock.UtcNow; }

                if (linkLost)
                {
                    lock (_gate) _failures++;
                    var err = _endpoint.Diagnostics.LastError ?? "link lost";
                    var lostDiag = _endpoint.Diagnostics;
                    _lostAt ??= _clock.UtcNow;
                    SetState(EndpointState.Faulted, "[PLC_LINK_LOST] Mất kết nối PLC.", err);
                    MarkAllDisconnected(err);
                    await _endpoint.DisconnectAsync();
                    LogLimited("LINK_LOST", PlcLogLevel.Warning, null, $"Connection lost: {err}. Reconnecting in {backoff} ms.", LinkLostArgs(lostDiag, err, backoff));
                    await _wake.WaitAsync(TimeSpan.FromMilliseconds(backoff), ct);
                    backoff = Math.Min(backoff * 2, _options.ReconnectMaxDelayMs);
                    continue;
                }
                var interval = _config.PollingIntervalMs ?? _options.SimulatorPollingIntervalMs;
                await _wake.WaitAsync(TimeSpan.FromMilliseconds(Math.Max(10, interval)), ct);   // woken early by a queued write
            }
        }
        catch (OperationCanceledException) { /* stopping */ }
        catch (Exception ex)
        {
            SetState(EndpointState.Faulted, "[PLC_WORKER_CRASHED] Worker dừng do lỗi không mong đợi.", ex.Message);
            _events.Log(PlcLogLevel.Error, _plcId, null, "WORKER_CRASH", ex.ToString(), PlcDiag.Args(PlcDiagCodes.WorkerCrashed, PlcDiagStages.State, ("exception", ex.GetType().Name)));
        }
        finally { FailPendingWrites("STOPPED", "Kết nối PLC đã dừng."); }
    }

    private void FailPendingWrites(string code, string message)
    {
        while (_writes.Reader.TryRead(out var w)) w.Done.TrySetResult(new WriteResult(false, code, message));
        while (_reads.Reader.TryRead(out var r)) CompleteRead(r, new ReadResult(false, code, message));
    }

    private void MarkAllDisconnected(string? reason)
    {
        MarkSensorsUnknown(PointQuality.Disconnected);   // CR-142: unknown while the link is down; read again after the reconnect
        foreach (var s in _stations)
        {
            var changed = s.MarkDisconnected(reason);
            if (changed.Count > 0) _events.Publish("StationIoChanged", s.Snapshot(false, changed));
        }
    }

    // -------------------------------------------------------------------------------------------------------------------- diagnostics (logging only; none of this changes behaviour)
    private IReadOnlyDictionary<string, object?> DisabledArgs()
    {
        var (code, stage) = PlcDiag.Infer("DISABLED", _disabledReason ?? "");
        return PlcDiag.Args(code, stage, ("reason", _disabledReason), ("ip", _config.IpAddress), ("port", _config.Port), ("mode", _mode.ToString()),
            ("allowLiveConnection", _options.AllowLiveConnection), ("tcpAttempted", false));
    }

    private IReadOnlyDictionary<string, object?> ConnectFailedArgs(Exception ex, long durationMs, int backoffMs)
    {
        var reconnect = _everConnected;
        var r = PlcDiagClassifier.Classify(ex, reconnect ? PlcDiagStages.Retry : PlcDiagStages.Tcp, reconnect ? PlcDiagCodes.ReconnectFailed : PlcDiagCodes.ConnectFailed);
        return PlcDiag.From(r, ("error", ex.Message), ("exception", ex.GetType().Name), ("ip", _config.IpAddress), ("port", _config.Port), ("durationMs", durationMs),
            ("retry", _failures), ("backoffMs", backoffMs), ("reconnect", reconnect), ("tcpAttempted", true),
            ("connectTimeoutMs", _config.ConnectTimeoutMs ?? _config.TimeoutMs),
            ("downtimeSeconds", _lostAt is { } l ? (int)(_clock.UtcNow - l).TotalSeconds : null));
    }

    private IReadOnlyDictionary<string, object?> LinkLostArgs(PlcDiagnostics d, string err, int backoffMs)
    {
        var code = d.LastErrorCode ?? PlcDiagClassifier.ClassifyText(err, PlcDiagCodes.ConnectionLost);
        return PlcDiag.Args(code, PlcDiagStages.Tcp, ("error", err), ("socketError", d.LastSocketError), ("backoffMs", backoffMs), ("retry", _failures),
            ("lastEndCode", d.LastEndCode), ("lastLatencyMs", d.LastLatencyMs), ("ip", _config.IpAddress), ("port", _config.Port));
    }

    private void LogTcpConnected(long durationMs, int priorFailures, DateTimeOffset? lostAt, bool recovery)
    {
        try
        {
            var downtime = lostAt is { } l ? (int?)(int)(_clock.UtcNow - l).TotalSeconds : null;
            _events.Log(PlcLogLevel.Info, _plcId, null, "TCP_CONNECTED", $"TCP connected to {_config.IpAddress}:{_config.Port} in {durationMs} ms" + (recovery ? $" after {priorFailures} failed attempt(s)" : ""),
                PlcDiag.Args(null, recovery ? PlcDiagStages.Recovery : PlcDiagStages.Tcp, ("ip", _config.IpAddress), ("port", _config.Port), ("durationMs", durationMs),
                    ("retries", priorFailures), ("downtimeSeconds", downtime), ("recovered", recovery), ("reconnects", _reconnects), ("mode", _mode.ToString())));
        }
        catch (Exception) { /* diagnostics must never disturb the worker */ }
    }

    private IReadOnlyDictionary<string, object?> ReadBadArgs(IReadOnlyList<PointReading> readings, int bad)
    {
        var first = readings.First(r => r.Quality == PointQuality.Bad).Error;
        var code = PlcDiagClassifier.ClassifyText(first, PlcDiagCodes.ReadFailed)!;
        var m = System.Text.RegularExpressions.Regex.Match(first ?? "", "end code (0x[0-9A-Fa-f]+)");
        return PlcDiag.Args(code, code is PlcDiagCodes.EndCodeError or PlcDiagCodes.ProtocolError ? PlcDiagStages.Mc : PlcDiagStages.Read, ("count", bad), ("error", first), ("endCode", m.Success ? m.Groups[1].Value : null));
    }

    /// <summary>Says WHY an IO point generates no read traffic. Logged when the count changes (and once after every (re)connect), never once per cycle.</summary>
    private void LogNotApprovedOnChange(StationIoHandler station, IReadOnlyList<PointReading> readings)
    {
        try
        {
            var notConfigured = 0;
            foreach (var r in readings) if (r.Quality == PointQuality.NotConfigured) notConfigured++;
            if (_notApprovedLogged.TryGetValue(station.StationId, out var last) ? last == notConfigured : notConfigured == 0) { _notApprovedLogged[station.StationId] = notConfigured; return; }
            _notApprovedLogged[station.StationId] = notConfigured;
            if (notConfigured == 0) return;
            var ids = readings.Where(r => r.Quality == PointQuality.NotConfigured).Select(r => r.PointId).ToHashSet();
            var points = station.Points.Where(p => ids.Contains(p.Id)).ToList();
            var noAddress = points.Count(p => string.IsNullOrWhiteSpace(p.Address));
            var notApproved = points.Count - noAddress;
            _events.Log(PlcLogLevel.Info, _plcId, station.StationId, "IO_NOT_APPROVED",
                $"{notConfigured}/{station.Points.Count} IO point(s) are not polled ({noAddress} without an address, {notApproved} with an address that is invalid or overlaps another point): no read request is sent for them.",
                PlcDiag.Args(PlcDiagCodes.IoPointNotApproved, PlcDiagStages.Read, ("count", notConfigured), ("total", station.Points.Count), ("noAddress", noAddress),
                    ("notApproved", notApproved), ("sample", string.Join(",", points.Take(5).Select(p => p.SignalName)))));
        }
        catch (Exception) { /* diagnostics must never disturb the worker */ }
    }

    /// <summary>Same message at most once per minute per key, so a dead PLC does not flood the log.</summary>
    private void LogLimited(string key, PlcLogLevel level, string? stationId, string message, IReadOnlyDictionary<string, object?>? args = null)
    {
        var now = _clock.UtcNow;
        lock (_gate)
        {
            if (_lastLogged.TryGetValue(key, out var t) && now - t < TimeSpan.FromSeconds(60)) return;
            _lastLogged[key] = now;
        }
        _events.Log(level, _plcId, stationId, key, message, args);
    }
}
