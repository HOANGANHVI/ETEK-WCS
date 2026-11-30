using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using WCS.Application.Abstractions;
using WCS.Application.Common;
using WCS.Application.Config;
using WCS.Application.Fleet;
using WCS.Application.Plc;
using WCS.Application.RealDispatch;
using WCS.Domain.Config;
using WCS.Domain.Plc;
using WCS.Domain.Rcs;
using WCS.Domain.Users;

namespace WCS.Application.RuntimeSettings;

// ------------------------------------------------------------------------------------------------ what an Admin may change

public sealed record RealRcsSettings(string ServicePath, string ClientCode, int TimeoutSeconds, int Port, string CancelMode, int StatusCheckSeconds,
    Dictionary<string, LocationMapping> Locations, Dictionary<string, ProcessMapping> Processes, ProcessMapping? LegTemplate,
    bool CallbackEnabled, string CallbackHeaderName, List<string> CallbackAllowedSources);

public sealed record NetworkSettings(bool AllowNetworkProbe, string FleetSource);

public sealed record PlcSwitchSettings(PlcRuntimeMode Mode, bool AllowLiveConnection, bool WriteEnabled);

/// <summary>One group as the UI shows it. <c>Saved</c> = false: the values come from the deployment configuration.</summary>
public sealed record SettingsGroup<T>(T Values, bool Saved, DateTimeOffset? UpdatedAt, string? UpdatedBy);

/// <param name="CallbackPath">Fixed by the deployment (the route is registered at start).</param>
/// <param name="Problems">What is still missing before a task or leg can be sent to the real RCS.</param>
/// <param name="FlowLocations">Every location the task flows name: each needs a position code before the mode can be switched to Real.</param>
public sealed record RuntimeSettingsView(SettingsGroup<RealRcsSettings> RealRcs, bool CallbackSecretSet, string CallbackPath, IReadOnlyList<string> Problems,
    SettingsGroup<NetworkSettings> Network, SettingsGroup<PlcSwitchSettings> Plc, int PlcWriteDeclarations, IReadOnlyList<string> PlcReservedAddresses, IReadOnlyList<string> FlowLocations);

public interface IRuntimeSettingsRepository
{
    Task<IReadOnlyList<RuntimeSetting>> ListAsync(CancellationToken ct = default);
    Task<RuntimeSetting?> GetAsync(string kind, CancellationToken ct = default);
    void Add(RuntimeSetting row);
}

/// <summary>An options value that is read again on every access, so a saved change is used without a restart.</summary>
public sealed class LiveOptions<T>(Func<T> current) : IOptions<T> where T : class
{
    public T Value => current();
}

/// <summary>
/// CR-081: the deployment switches that used to be changeable only in the .env file. Each group starts from the deployment configuration and is replaced by what an Admin saves.
/// Snapshots are cached and replaced as a whole. Saving never sends anything to the RCS or a PLC.
/// </summary>
public sealed class RuntimeSettingsService(IServiceScopeFactory scopes, IOptionsFactory<RealDispatchOptions> realFactory, IOptionsFactory<RcsFleetOptions> fleetFactory,
    IOptionsFactory<PlcRuntimeOptions> plcFactory, IOptionsFactory<NetworkSwitches> networkFactory, IServiceProvider services, ILogger<RuntimeSettingsService> logger)
{
    public const string RealRcsKind = "RealRcs", NetworkKind = "Network", PlcKind = "Plc";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    private readonly object _gate = new();
    private readonly SemaphoreSlim _write = new(1, 1);
    private Dictionary<string, RuntimeSetting> _rows = [];
    private volatile bool _loaded;
    private RealDispatchOptions? _real;
    private RcsFleetOptions? _fleetConfigured, _fleetReal;
    private PlcRuntimeOptions? _plc;

    // ------------------------------------------------------------------ the effective options
    public RealDispatchOptions RealDispatch { get { lock (_gate) return _real ??= BuildReal(); } }

    /// <summary>The fleet list comes from the real RCS whenever the operating mode is Real; otherwise from the source an Admin (or the deployment) chose.</summary>
    public RcsFleetOptions Fleet
    {
        get
        {
            var realMode = services.GetService<IExecutionModeProvider>()?.Current.Mode == ExecutionMode.Real;
            lock (_gate)
            {
                if (!realMode) return _fleetConfigured ??= BuildFleet(false);
                return _fleetReal ??= BuildFleet(true);
            }
        }
    }

    public PlcRuntimeOptions Plc { get { lock (_gate) return _plc ??= BuildPlc(); } }

    public bool AllowNetworkProbe => Stored<NetworkSettings>(NetworkKind)?.AllowNetworkProbe ?? networkFactory.Create(Options.DefaultName).AllowNetworkProbe;

    private T? Stored<T>(string kind) where T : class
    {
        string? json;
        lock (_gate) json = _rows.TryGetValue(kind, out var r) ? r.SettingsJson : null;
        return json is null ? null : JsonSerializer.Deserialize<T>(json, Json);
    }

    private RealDispatchOptions BuildReal()
    {
        var o = realFactory.Create(Options.DefaultName);
        if (!_rows.TryGetValue(RealRcsKind, out var row) || JsonSerializer.Deserialize<RealRcsSettings>(row.SettingsJson, Json) is not { } s) return o;
        o.ServicePath = s.ServicePath; o.ClientCode = s.ClientCode; o.TimeoutSeconds = s.TimeoutSeconds; o.Port = s.Port; o.CancelMode = s.CancelMode; o.StatusCheckSeconds = s.StatusCheckSeconds;
        o.Locations = new Dictionary<string, LocationMapping>(s.Locations, StringComparer.OrdinalIgnoreCase);
        o.Processes = new Dictionary<string, ProcessMapping>(s.Processes, StringComparer.OrdinalIgnoreCase);
        o.LegTemplate = s.LegTemplate;
        o.Callback.Enabled = s.CallbackEnabled; o.Callback.HeaderName = s.CallbackHeaderName; o.Callback.AllowedSources = s.CallbackAllowedSources;
        o.Callback.SharedSecret = Unprotect(row.ProtectedSecret);
        return o;
    }

    private string Unprotect(string? value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        using var scope = scopes.CreateScope();
        try { return scope.ServiceProvider.GetRequiredService<ISecretProtector>().Unprotect(value); }
        catch (Exception ex)
        {   // fail closed: an unreadable secret authenticates nobody
            logger.LogError(ex, "The stored RCS callback secret cannot be read; enter it again. Callbacks that need it are refused. {EventCode}", "RUNTIME_SECRET_UNREADABLE");
            return Guid.NewGuid().ToString("N");
        }
    }

    private RcsFleetOptions BuildFleet(bool realMode)
    {
        var o = fleetFactory.Create(Options.DefaultName);
        if (_rows.TryGetValue(NetworkKind, out var row) && JsonSerializer.Deserialize<NetworkSettings>(row.SettingsJson, Json) is { } s) o.Source = s.FleetSource;
        if (realMode) o.Source = "Real";
        return o;
    }

    private PlcRuntimeOptions BuildPlc()
    {
        var o = plcFactory.Create(Options.DefaultName);
        if (!_rows.TryGetValue(PlcKind, out var row) || JsonSerializer.Deserialize<PlcSwitchSettings>(row.SettingsJson, Json) is not { } s) return o;
        o.Mode = s.Mode; o.AllowLiveConnection = s.AllowLiveConnection; o.Write.Enabled = s.WriteEnabled;
        return o;
    }

    // ------------------------------------------------------------------ load
    public async Task EnsureLoadedAsync(CancellationToken ct = default)
    {
        if (!_loaded) await ReloadAsync(ct);
    }

    public async Task ReloadAsync(CancellationToken ct = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        var rows = await scope.ServiceProvider.GetRequiredService<IRuntimeSettingsRepository>().ListAsync(ct);
        lock (_gate)
        {
            _rows = rows.ToDictionary(r => r.Kind);
            _real = null; _fleetConfigured = null; _fleetReal = null; _plc = null;
            _loaded = true;
        }
    }

    // ------------------------------------------------------------------ view
    public async Task<RuntimeSettingsView> GetAsync(CancellationToken ct = default)
    {
        await ReloadAsync(ct);
        var real = RealDispatch; var plc = Plc;
        var fleetSource = Stored<NetworkSettings>(NetworkKind)?.FleetSource ?? fleetFactory.Create(Options.DefaultName).Source;
        return new RuntimeSettingsView(
            Group(RealRcsKind, ToSettings(real)), real.Callback.SharedSecret.Length > 0, real.Callback.Path, RealDispatchReadiness.Report(real),
            Group(NetworkKind, new NetworkSettings(AllowNetworkProbe, fleetSource)),
            Group(PlcKind, new PlcSwitchSettings(plc.Mode, plc.AllowLiveConnection, plc.Write.Enabled)),
            PlcWriteGuard.Declarations(plc).Count, plc.Write.ReservedAddresses,
            services.GetService<WCS.Application.Flows.IFlowCatalog>()?.All
                .SelectMany(f => f.AllowedRequestStations.Concat(f.SourceGroups.SelectMany(g => g)).Concat(f.DestinationGroups.SelectMany(g => g)))
                .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToList() ?? []);
    }

    private SettingsGroup<T> Group<T>(string kind, T values)
    {
        lock (_gate) return _rows.TryGetValue(kind, out var r) ? new(values, true, r.UpdatedAt, r.UpdatedBy) : new(values, false, null, null);
    }

    private static RealRcsSettings ToSettings(RealDispatchOptions o) => new(o.ServicePath, o.ClientCode, o.TimeoutSeconds, o.Port, o.CancelMode, o.StatusCheckSeconds,
        new(o.Locations), new(o.Processes), o.LegTemplate, o.Callback.Enabled, o.Callback.HeaderName, o.Callback.EffectiveSources.ToList());

    // ------------------------------------------------------------------ save
    /// <param name="callbackSecret">null = keep the current secret; "" = remove it; otherwise the new one.</param>
    public async Task SaveRealRcsAsync(RealRcsSettings input, string? callbackSecret, string reason, string actor, CancellationToken ct = default)
    {
        await ReloadAsync(ct);
        var current = RealDispatch;
        var secret = callbackSecret ?? current.Callback.SharedSecret;
        var s = Validate(input, secret);
        await SaveAsync(RealRcsKind, s, secret.Length == 0 ? null : secret, reason, actor,
            $"locations {s.Locations.Count}, processes {s.Processes.Count}, leg template {(s.LegTemplate?.TaskTyp is { Length: > 0 } t ? t : "none")}, " +
            $"callback {(s.CallbackEnabled ? "on" : "off")}, secret {(secret.Length == 0 ? "none" : callbackSecret is null ? "kept" : "replaced")}, allowed sources {s.CallbackAllowedSources.Count}", ct);
    }

    public Task SaveNetworkAsync(NetworkSettings input, string reason, string actor, CancellationToken ct = default)
    {
        var source = new[] { "Simulator", "Real" }.FirstOrDefault(x => x.Equals(input.FleetSource?.Trim(), StringComparison.OrdinalIgnoreCase))
            ?? throw AppException.Validation("SETTINGS_INVALID", "The fleet source is Simulator or Real.");
        return SaveAsync(NetworkKind, input with { FleetSource = source }, null, reason, actor, $"network probe {input.AllowNetworkProbe}, fleet source {source}", ct);
    }

    public Task SavePlcAsync(PlcSwitchSettings input, bool confirmRealPlc, bool production, string reason, string actor, CancellationToken ct = default)
    {
        if (!Enum.IsDefined(input.Mode)) throw AppException.Validation("SETTINGS_INVALID", "Unknown PLC mode.");
        var reachesRealPlc = input.Mode != PlcRuntimeMode.Simulator && (input.AllowLiveConnection || input.WriteEnabled);
        if (reachesRealPlc && !confirmRealPlc) throw AppException.Rejected("PLC_REAL_NOT_CONFIRMED", "Confirm that the system may connect to (and, if enabled, write to) real PLCs.");
        var current = plcFactory.Create(Options.DefaultName);
        if (production && input.Mode == PlcRuntimeMode.Simulator && current.Integration.Enabled)
            throw AppException.Rejected("PLC_SIMULATOR_WITH_INTEGRATION", "In Production the PLC simulator cannot be combined with Plc:Integration:Enabled (no automatic handshake on simulated data).");
        return SaveAsync(PlcKind, input, null, reason, actor, $"mode {input.Mode}, live connection {input.AllowLiveConnection}, write {input.WriteEnabled}", ct);
    }

    private static RealRcsSettings Validate(RealRcsSettings s, string secret)
    {
        static Exception Bad(string message) => AppException.Validation("SETTINGS_INVALID", message);
        var o = new RealDispatchOptions { ServicePath = s.ServicePath?.Trim() ?? "", ClientCode = s.ClientCode?.Trim() ?? "", TimeoutSeconds = s.TimeoutSeconds, CancelMode = s.CancelMode?.Trim() ?? "" };
        var problems = RealDispatchReadiness.GlobalProblems(o).ToList();
        if (s.Port is < 0 or > 65535) problems.Add("The port is 0 (use the saved RCS connection) or 1-65535.");
        if (s.StatusCheckSeconds is < 1 or > 3600) problems.Add("The status check interval is 1-3600 seconds.");

        var locations = new Dictionary<string, LocationMapping>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, m) in s.Locations ?? [])
        {
            var code = key.Trim();
            var clean = new LocationMapping { PositionCode = m.PositionCode?.Trim() ?? "", Type = m.Type?.Trim() ?? "" };
            if (code.Length == 0 || !locations.TryAdd(code, clean)) throw Bad($"Location code '{key}' is empty or repeated.");
            if (RealDispatchReadiness.LocationProblem(code, clean) is { } p) problems.Add(p);
        }
        var processes = new Dictionary<string, ProcessMapping>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, m) in s.Processes ?? [])
        {
            var name = new string(key.Where(char.IsLetterOrDigit).ToArray());
            var flow = Enum.GetValues<WCS.Domain.Common.ProcessFlow>().Cast<WCS.Domain.Common.ProcessFlow?>().FirstOrDefault(f => string.Equals(f.ToString(), name, StringComparison.OrdinalIgnoreCase))
                ?? throw Bad($"'{key}' is not a process flow.");
            var clean = Clean(m);
            if (!processes.TryAdd(flow.ToString(), clean)) throw Bad($"Process {flow} is repeated.");
            if (RealDispatchReadiness.ProcessProblem(flow, clean) is { } p) problems.Add(p);
        }
        var leg = s.LegTemplate is { } t && !string.IsNullOrWhiteSpace(t.TaskTyp) ? Clean(t) : null;
        if (leg is not null && RealDispatchReadiness.LegTemplateProblem(new RealDispatchOptions { LegTemplate = leg }) is { } lp) problems.Add(lp);

        var sources = (s.CallbackAllowedSources ?? []).Select(x => x?.Trim() ?? "").Where(x => x.Length > 0).ToList();
        foreach (var source in sources)
            if (!(source.Contains('/') ? IPNetwork.TryParse(source, out _) : IPAddress.TryParse(source, out _))) problems.Add($"'{source}' is not an IP address or CIDR range.");
        var header = s.CallbackHeaderName?.Trim() ?? "";
        if (secret.Length > 0 && header.Length == 0) problems.Add("A shared secret needs a header name.");
        if (s.CallbackEnabled && secret.Length == 0 && sources.Count == 0) problems.Add("The callback needs a shared secret and/or allowed source addresses before it can be switched on.");
        if (problems.Count > 0) throw Bad(string.Join(" ", problems.Take(5)));

        return new RealRcsSettings(o.ServicePath, o.ClientCode, s.TimeoutSeconds, s.Port, o.CancelMode, s.StatusCheckSeconds, locations, processes, leg, s.CallbackEnabled, header, sources);

        static ProcessMapping Clean(ProcessMapping m) => new()
        {
            TaskTyp = m.TaskTyp?.Trim() ?? "",
            PositionPath = (m.PositionPath ?? []).Select(x => x.Trim()).Where(x => x.Length > 0).ToList(),
            PodDir = Blank(m.PodDir), PodTyp = Blank(m.PodTyp), Priority = Blank(m.Priority), TaskMode = Blank(m.TaskMode),
        };
        static string? Blank(string? x) => string.IsNullOrWhiteSpace(x) ? null : x.Trim();
    }

    private async Task SaveAsync<T>(string kind, T values, string? secret, string reason, string actor, string summary, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(reason) || reason.Trim().Length > 500) throw AppException.Validation("REASON_REQUIRED", "A reason is required (at most 500 characters).");
        await _write.WaitAsync(ct);
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var sp = scope.ServiceProvider;
            var protectedSecret = secret is null ? null : sp.GetRequiredService<ISecretProtector>().Protect(secret);
            var uow = sp.GetRequiredService<IUnitOfWork>();
            var repository = sp.GetRequiredService<IRuntimeSettingsRepository>();
            var audit = sp.GetRequiredService<Auth.IAuditLog>();
            var json = JsonSerializer.Serialize(values, Json);
            var now = sp.GetRequiredService<IClock>().UtcNow;
            await uow.ExecuteAsync(async t =>
            {
                var row = await repository.GetAsync(kind, t);
                var before = row?.SettingsJson;
                if (row is null) { row = new RuntimeSetting(kind); repository.Add(row); }
                row.Save(json, protectedSecret, actor, now);
                audit.Enlist(new Auth.AuditRecord("RUNTIME_SETTINGS_SAVE", actor, "Admin", "RuntimeSetting", kind, AuditResult.Success, $"{summary}. Reason: {reason.Trim()}",
                    before is null ? null : JsonSerializer.Deserialize<JsonElement>(before), JsonSerializer.Deserialize<JsonElement>(json)));
                return 0;
            }, ct);
        }
        finally { _write.Release(); }
        await ReloadAsync(CancellationToken.None);
        logger.LogWarning("Runtime settings {Kind} saved by {Actor}: {Summary}. {EventCode}", kind, actor, summary, "RUNTIME_SETTINGS_SAVED");
    }
}

/// <summary>The part of the "Integration" configuration that is a runtime switch.</summary>
public sealed class NetworkSwitches
{
    public bool AllowNetworkProbe { get; set; }
}
