using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using WCS.Application.Abstractions;
using WCS.Application.Common;
using WCS.Domain.Common;
using WCS.Application.Logging;
using WCS.Application.RealDispatch;
using WCS.Domain.Config;
using WCS.Domain.Rcs;
using WCS.Infrastructure.ModeControl;
using WCS.Infrastructure.Persistence;

namespace WCS.Infrastructure.Diagnostics;

/// <summary>
/// CR-082: everything needed to analyse an RCS test trip on another machine, as ONE JSON file: the trips and their steps, every request sent with its answer, every stored callback (also the unmatched and
/// invalid ones), the HTTP calls that reached the callback path (also the refused ones, from the system log), warnings and errors, the audit trail and the configuration WITHOUT secrets.
/// Read only. Bodies and texts are masked again before they leave. The file holds internal addresses: it is for the project team, not for a public place.
/// </summary>
public sealed class RcsTripLogExport(WcsDbContext db, IClock clock, IConfiguration configuration, IOptions<RealDispatchOptions> real, IExecutionModeProvider mode)
{
    public const int MaxHours = 168;
    private const int Take = 3000;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true, Converters = { new JsonStringEnumConverter() }, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static string? Body(string? text) => text is null ? null : RcsPayloadMasker.MaskText(text);
    private static string? Text(string? text) => text is null ? null : LogSanitizer.Redact(text, 8000);

    public async Task<(byte[] Content, string FileName)> BuildAsync(int hours, CancellationToken ct = default)
    {
        hours = Math.Clamp(hours, 1, MaxHours);
        var now = clock.UtcNow; var from = now.AddHours(-hours).ToUniversalTime();
        var o = real.Value; var build = BuildInfo.Current;

        var connection = await db.ConnectionSettings.AsNoTracking().Where(x => x.Kind == ConnectionKind.Rcs).Select(x => new { x.Enabled, x.SettingsJson, hasStoredSecret = x.ProtectedSecrets != null && x.ProtectedSecrets != "", x.UpdatedAt, x.UpdatedBy }).FirstOrDefaultAsync(ct);
        var trips = await db.RcsTrips.AsNoTracking().Where(x => x.UpdatedAt >= from || x.State != RcsTripState.Closed).OrderBy(x => x.CreatedAt).Take(200).ToListAsync(ct);
        var tripIds = trips.Select(x => x.Id).ToList();
        var steps = await db.RcsTripSteps.AsNoTracking().Where(x => tripIds.Contains(x.TripId)).OrderBy(x => x.TripId).ThenBy(x => x.Order).ToListAsync(ct);
        var templates = await db.RcsTripTemplates.AsNoTracking().OrderBy(x => x.Name).ToListAsync(ct);
        // newest first in the database, oldest first in the file: when there is too much, the oldest rows are the ones left out
        var plans = await db.ProcessRcsPlans.AsNoTracking().ToListAsync(ct);
        var planSteps = (await db.LegTriggerStates.AsNoTracking().Where(x => x.UpdatedAt >= from).OrderByDescending(x => x.UpdatedAt).Take(Take).ToListAsync(ct)).OrderBy(x => x.UpdatedAt).ToList();
        var planOrderIds = planSteps.Select(x => x.OrderId).Distinct().ToList();
        var planOrders = await db.TransportOrders.AsNoTracking().Where(x => planOrderIds.Contains(x.Id)).Select(x => new { x.Id, x.RequestKey, x.ProcessCode, State = x.State.ToString(), x.StateReason, x.CreatedAt }).ToListAsync(ct);
        var planEvents = (await db.RoutingEvents.AsNoTracking().Where(x => planOrderIds.Contains(x.OrderId)).OrderByDescending(x => x.OccurredAt).Take(Take).ToListAsync(ct)).OrderBy(x => x.OccurredAt).ToList();
        var continueRows = (await db.RcsContinueRequests.AsNoTracking().Where(x => x.UpdatedAt >= from).OrderByDescending(x => x.UpdatedAt).Take(Take).ToListAsync(ct)).OrderBy(x => x.UpdatedAt).ToList();
        var sessions = (await db.RcsTaskSessions.AsNoTracking().Where(x => x.UpdatedAt >= from).OrderByDescending(x => x.UpdatedAt).Take(Take).ToListAsync(ct)).OrderBy(x => x.UpdatedAt).ToList();
        var requests = (await db.RcsApiTests.AsNoTracking().Where(x => x.ExecutedAt >= from).OrderByDescending(x => x.ExecutedAt).Take(Take).ToListAsync(ct)).OrderBy(x => x.ExecutedAt).ToList();
        var callbacks = (await db.RcsCallbackLog.AsNoTracking().Where(x => x.ReceivedAt >= from).OrderByDescending(x => x.ReceivedAt).Take(Take).ToListAsync(ct)).OrderBy(x => x.ReceivedAt).ToList();
        var messages = (await db.RcsMessages.AsNoTracking().Where(x => x.CreatedAt >= from && x.Mode == ExecutionMode.Real).OrderByDescending(x => x.Seq).Take(Take).ToListAsync(ct)).OrderBy(x => x.Seq).ToList();
        var system = (await db.SystemLog.AsNoTracking().Where(x => x.OccurredAt >= from && (x.Level != "Information" || (x.EventCode != null && (x.EventCode.StartsWith("RCS_") || x.EventCode.StartsWith("RUNTIME_") || x.EventCode == "STARTUP_SUMMARY" || x.EventCode == "EXECUTION_MODE_CHANGED"))))
            .OrderByDescending(x => x.OccurredAt).Take(Take).ToListAsync(ct)).OrderBy(x => x.OccurredAt).ToList();
        var audit = (await db.AuditLog.AsNoTracking().Where(x => x.OccurredAt >= from && (x.Action.StartsWith("RCS_") || x.Action.StartsWith("EXECUTION_MODE") || x.Action == "RUNTIME_SETTINGS_SAVE" || x.Action.StartsWith("CONNECTION")))
            .OrderByDescending(x => x.OccurredAt).Take(Take).ToListAsync(ct)).OrderBy(x => x.OccurredAt).ToList();

        var file = new
        {
            about = "ETEK WCS - log of RCS test trips (CR-082). Contains internal addresses; secrets are masked.",
            generatedAt = now, generatedLocal = now.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss zzz"), hours,
            system = new { version = build.Version, gitCommit = build.GitCommit, buildTime = build.BuildTime, operatingMode = mode.Current.Mode.ToString() },
            configuration = new
            {
                rcsConnection = connection is null ? null : new { connection.Enabled, settings = Body(connection.SettingsJson), connection.hasStoredSecret, connection.UpdatedAt, connection.UpdatedBy },
                callback = new { o.Callback.Enabled, o.Callback.Path, o.Callback.HeaderName, secretSet = o.Callback.SharedSecret.Length > 0, allowedSources = o.Callback.EffectiveSources, o.Callback.MaxBodyBytes },
                remoteCallbackOnly = configuration.GetValue("Deployment:RemoteCallbackOnly", false),
                trustForwardedHeaders = configuration["Deployment:TrustForwardedHeaders"], trustedProxies = configuration.GetSection("Deployment:TrustedProxyNetworks").Get<string[]>(),
            },
            counts = new { trips = trips.Count, requests = requests.Count, callbacks = callbacks.Count, systemLog = system.Count, audit = audit.Count },
            templates = templates.Select(t => new { t.Name, t.TaskTyp, t.AgvCode, t.PathJson, t.StepsJson, t.UpdatedAt, t.UpdatedBy }),
            trips = trips.Select(t => new { trip = t, steps = steps.Where(s => s.TripId == t.Id) }),
            processPlans = plans.Select(p => new { p.ProcessCode, p.Enabled, p.PlanJson, p.UpdatedAt, p.UpdatedBy }),
            processOrders = planOrders, processSteps = planSteps, processEvents = planEvents, rcsSessions = sessions, continueRequests = continueRows,
            requestsToRcs = requests.Select(x => new { x.ExecutedAt, x.Username, x.Api, reqCode = x.RequestId, x.Endpoint, x.Outcome, x.Success, x.HttpStatus, x.RcsCode, x.RcsMessage, x.DurationMs, error = Text(x.ErrorMessage), request = Body(x.RequestJson), response = Body(x.ResponseJson), x.ResponseTruncated }),
            callbacksStored = callbacks.Select(x => new { x.ReceivedAt, x.SourceAddress, x.Path, x.Method, x.TaskCode, x.RobotCode, x.PositionCode, x.ReqCode, state = x.State.ToString(), x.DuplicateCount, x.ProcessedAt, note = Text(x.ErrorMessage), request = Body(x.RequestJson), response = Body(x.ResponseJson) }),
            dispatchMessages = messages.Select(x => new { x.CreatedAt, direction = x.Direction.ToString(), x.MessageType, x.RequestCode, x.Endpoint, x.HttpStatusCode, x.Result, x.ErrorCode, error = Text(x.ErrorMessage), payload = Body(x.Payload) }),
            systemLog = system.Select(x => new { x.OccurredAt, x.Level, x.EventCode, x.Source, message = Text(x.Message), details = Text(x.DetailsJson), exception = Text(x.Exception), x.CorrelationId }),
            audit = audit.Select(x => new { x.OccurredAt, x.Actor, x.Action, x.TargetType, x.TargetId, result = x.Result.ToString(), detail = Text(x.Detail), x.IpAddress }),
        };
        return (JsonSerializer.SerializeToUtf8Bytes(file, Json), $"wcs-rcs-trip-log-{now.ToLocalTime():yyyyMMdd-HHmmss}.json");
    }
}
