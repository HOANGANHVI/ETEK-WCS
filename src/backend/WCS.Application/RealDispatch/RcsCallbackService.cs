using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using WCS.Application.Abstractions;
using WCS.Application.RcsIntegration;
using WCS.Domain.Common;
using WCS.Domain.Rcs;
using WCS.Domain.RcsDiagnostics;

namespace WCS.Application.RealDispatch;

public enum RcsCallbackStatus { Disabled, Unauthorized, Invalid, Applied, Duplicate, Ignored, Unclassified, Unmatched, Conflict, NeedsReview, Deferred, Failed, NotSaved }

/// <param name="Code">The RCS-2000 status code returned in the answer ("0" succeeded, "1" failed; Appendix A).</param>
public sealed record RcsCallbackResult(RcsCallbackStatus Status, string Code, string Message, string? ReqCode);

/// <summary>
/// CR-030: the RCS -> WCS callback <c>agvCallback</c> (RCS-2000 API V3.3, 5.3.1). Authentication is NOT defined by the API document, so none is invented: a callback is accepted only when the
/// WCS-side checks that ARE configured all pass, and it is refused outright when none is configured. A callback never confirms a pick or a drop and never completes a task: it can only
/// tell WCS which AMR the RCS chose (recorded by the existing CR-028 rules), that the AMR started, that the RCS ended the task (does NOT complete it without a confirmed drop) or that the task was cancelled.
/// A repeated reqCode is a duplicate (the RCS repeats a request with the same reqCode); an out-of-order event is noted and ignored by the existing state machine.
/// </summary>
public sealed class RcsCallbackService(IOptions<RealDispatchOptions> options, ITaskOrchestrator orchestrator, IRcsMessageRecorder recorder, RcsIntegrationService integration, RcsTrips.IRcsTripRepository trips, Routing.RcsPlanHandshake plans, ILogger<RcsCallbackService> logger)
{
    public string Path => options.Value.Callback.Path;
    public string HeaderName => options.Value.Callback.HeaderName;
    public int MaxBodyBytes => Math.Max(1024, options.Value.Callback.MaxBodyBytes);

    /// <summary>True when the caller is authenticated by EVERY configured mechanism; false when none is configured.</summary>
    public RcsCallbackStatus Authenticate(string? headerValue, IPAddress? remote)
    {
        var o = options.Value.Callback;
        if (!o.Enabled) return RcsCallbackStatus.Disabled;
        if (!o.AuthenticationConfigured) return RcsCallbackStatus.Unauthorized;   // fail closed
        if (!string.IsNullOrEmpty(o.SharedSecret))
        {
            if (string.IsNullOrEmpty(headerValue)) return RcsCallbackStatus.Unauthorized;
            var a = SHA256.HashData(Encoding.UTF8.GetBytes(o.SharedSecret));
            var b = SHA256.HashData(Encoding.UTF8.GetBytes(headerValue));
            if (!CryptographicOperations.FixedTimeEquals(a, b)) return RcsCallbackStatus.Unauthorized;
        }
        if (o.EffectiveSources.Count > 0 && (remote is null || !o.EffectiveSources.Any(s => InRange(remote, s)))) return RcsCallbackStatus.Unauthorized;
        return RcsCallbackStatus.Applied;   // "authenticated"
    }

    /// <summary>
    /// CR-080: an AUTHENTICATED callback is SAVED (masked, one row per distinct content) before the RCS is answered. A stored callback is acknowledged with code "0" whatever its method and whether or
    /// not it matches a task; what WCS could not handle waits in the inbox for reconciliation. Code "1" = required fields are missing, or the callback could not be saved. The caller authenticates first; a refused call is never stored.
    /// CR-038: it is also recorded in the communication monitor, linked to the task by its code.
    /// </summary>
    public async Task<RcsCallbackResult> HandleAsync(string? body, CancellationToken ct = default, string? source = null)
    {
        using var _origin = TraceOrigin.Begin(TraceOrigin.RcsCallback);
        var (fields, valid, why) = Parse(body);
        StoredCallback stored;
        try { stored = await integration.StoreCallbackAsync(fields, body ?? "", Options.Callback.Path, source, valid, ct); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "RCS callback {ReqCode} could not be saved; it is answered as failed. {EventCode}", fields.ReqCode, "RCS_CALLBACK_NOT_SAVED");
            return new(RcsCallbackStatus.NotSaved, "1", "The callback could not be saved.", fields.ReqCode);
        }

        RcsCallbackResult result; var requestCode = fields.TaskCode;
        if (!valid) result = new(RcsCallbackStatus.Invalid, "1", why!, fields.ReqCode);
        else if (stored.State == RcsCallbackState.Conflict) result = new(RcsCallbackStatus.Conflict, "0", "successful", fields.ReqCode);
        else if (!stored.IsNew && stored.State is not (RcsCallbackState.Received or RcsCallbackState.Failed)) result = new(RcsCallbackStatus.Duplicate, "0", "successful", fields.ReqCode);
        else (result, requestCode) = await ProcessAsync(stored.Id, fields, null, ct);

        // a repeat or a conflict is not processed, but its receipt is still recorded on the task it names
        if (valid && requestCode == fields.TaskCode)
            try { requestCode = (await integration.CorrelateAsync(fields.TaskCode!.Trim(), ct))?.RequestCode ?? requestCode; }
            catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogWarning(ex, "RCS callback {ReqCode} could not be linked for the monitor. {EventCode}", fields.ReqCode, "RCS_CALLBACK_NOT_LINKED"); }

        try { await integration.RecordCallbackResponseAsync(stored.Id, JsonSerializer.Serialize(new { code = result.Code, message = result.Message, reqCode = result.ReqCode ?? "" }), CancellationToken.None); }
        catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogWarning(ex, "The answer to RCS callback {ReqCode} could not be recorded. {EventCode}", fields.ReqCode, "RCS_CALLBACK_ANSWER_NOT_RECORDED"); }

        await recorder.RecordAsync(new RcsMessageEntry(WCS.Domain.Rcs.ExecutionMode.Real, WCS.Domain.Rcs.RcsMessageDirection.In, "AGV Callback" + (fields.Method is null ? "" : $": {fields.Method}"), "RCS callback (HTTP)", requestCode, Options.Callback.Path, "POST", 200, body,
            result.Status.ToString(), result.Status is RcsCallbackStatus.Applied or RcsCallbackStatus.Duplicate or RcsCallbackStatus.Ignored or RcsCallbackStatus.Unclassified ? null : "RCS_CALLBACK_" + result.Status.ToString().ToUpperInvariant(), result.Status == RcsCallbackStatus.Applied ? null : result.Message), CancellationToken.None);
        return result;
    }

    /// <summary>CR-080: another look at a stored callback that was not processed, did not match yet or failed. Writes only when its state changes.</summary>
    public async Task ReplayAsync(RcsCallbackLogEntry row, CancellationToken ct = default) =>
        await ProcessAsync(row.Id, new RcsCallbackFields(row.ReqCode, row.Method, row.TaskCode, row.RobotCode, row.PositionCode, row.BodyHash), row.State, ct);

    private RealDispatchOptions Options => options.Value;

    private async Task<(RcsCallbackResult Result, string? RequestCode)> ProcessAsync(Guid id, RcsCallbackFields cb, RcsCallbackState? replayOf, CancellationToken ct)
    {
        RcsCorrelation? c = null;
        try
        {
            c = await integration.CorrelateAsync(cb.TaskCode!.Trim(), ct);
            var (status, state, message) = await ApplyAsync(c, cb, ct);
            if (replayOf != state || state == RcsCallbackState.Failed) await integration.FinishCallbackAsync(id, state, c?.SessionId, message, ct);
            // a stored callback is acknowledged; the message says what WCS did with it
            return (new(status, "0", status == RcsCallbackStatus.NeedsReview ? "successful (kept for review)" : "successful", cb.ReqCode), c?.RequestCode ?? cb.TaskCode);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // the callback IS saved: it is acknowledged and tried again by the integration pass
            logger.LogError(ex, "RCS callback {ReqCode} was saved but could not be processed. {EventCode}", cb.ReqCode, "RCS_CALLBACK_PROCESSING_FAILED");
            await integration.FinishCallbackAsync(id, RcsCallbackState.Failed, c?.SessionId, "Processing failed: " + ex.GetType().Name, CancellationToken.None);
            return (new(RcsCallbackStatus.Failed, "0", "successful", cb.ReqCode), c?.RequestCode ?? cb.TaskCode);
        }
    }

    private async Task<(RcsCallbackStatus, RcsCallbackState, string?)> ApplyAsync(RcsCorrelation? c, RcsCallbackFields cb, CancellationToken ct)
    {
        // CR-082: a callback of a hand-driven test trip is kept for its screen; it changes nothing
        if (c is null && await trips.OwnsTaskCodeAsync(cb.TaskCode!.Trim(), ct)) return (RcsCallbackStatus.Ignored, RcsCallbackState.Ignored, "Recorded for an RCS test trip");
        if (c is null) return (RcsCallbackStatus.Unmatched, RcsCallbackState.Unmatched, "No RCS session and no task has this taskCode");
        // the create request is not answered yet: the task cannot take an event now, it is handled on a later pass
        if (c.SessionState == RcsSessionState.CreatePending) return (RcsCallbackStatus.Deferred, RcsCallbackState.Received, "Waiting for the answer of the create request");

        var method = cb.Method!.Trim();
        // CR-083: the callbacks of a process with an RCS plan move its steps (by method AND position, as configured)
        if (c.Owner == RcsSessionOwner.Leg && await plans.OnCallbackAsync(c.OwnerId, method, cb.PositionCode?.Trim(), ct) is { } planned)
            return planned.Applied ? (RcsCallbackStatus.Applied, RcsCallbackState.Applied, planned.Message) : (RcsCallbackStatus.Ignored, RcsCallbackState.Ignored, planned.Message);
        if (!IsKnownMethod(method))
        {
            await integration.NoteCallbackAsync(c, method, cb.PositionCode, ct);
            logger.LogInformation("RCS callback {ReqCode} method {Method} for task {TaskCode} has no agreed meaning; recorded without any change. {EventCode}", cb.ReqCode, method, cb.TaskCode, "RCS_CALLBACK_NOT_USED");
            return (RcsCallbackStatus.Unclassified, RcsCallbackState.Unclassified, "The method has no agreed meaning; recorded only");
        }
        SignalKind? kind = method.ToLowerInvariant() switch
        {
            "start" => SignalKind.AgvStarted,
            "outbin" => SignalKind.AgvStarted,            // "executing" (5.3.1): the AMR is carrying out the task
            "end" => SignalKind.RcsEnded,                 // the RCS ended the task: does NOT complete it without a confirmed drop
            "cancel" => SignalKind.RcsCancelConfirmed,
            _ => null,                                    // "ctu": cancel of a container pick/place request (CTU only): not used by WCS
        };
        if (kind is null) return (RcsCallbackStatus.Ignored, RcsCallbackState.Ignored, "Not used by WCS");
        if (c.Owner == RcsSessionOwner.Leg)
        {
            await integration.NoteCallbackAsync(c, method, cb.PositionCode, ct);
            return (RcsCallbackStatus.Ignored, RcsCallbackState.Ignored, "Recorded on the leg; no leg action is defined for it");
        }
        var r = await orchestrator.HandleSignalAsync(new TaskSignal(kind.Value, c.OwnerId, null, cb.RobotCode!.Trim(), $"rcs-cb:{cb.ReqCode!.Trim()}", ConfirmationSource.Rcs), ct);
        logger.LogInformation("RCS callback {ReqCode} {Method} task {TaskCode} robot {RobotCode} -> {Outcome}. {EventCode}", cb.ReqCode, method, cb.TaskCode, cb.RobotCode, r.Outcome, "RCS_CALLBACK");
        return r.Outcome switch
        {
            SignalOutcome.Applied => (RcsCallbackStatus.Applied, RcsCallbackState.Applied, null),
            SignalOutcome.Duplicate => (RcsCallbackStatus.Duplicate, RcsCallbackState.Applied, r.Message),
            SignalOutcome.Ignored => (RcsCallbackStatus.Ignored, RcsCallbackState.Ignored, r.Message),     // late / out of order: noted in the task history
            _ => (RcsCallbackStatus.NeedsReview, RcsCallbackState.NeedsReview, r.Message),                  // for example another robot than the task's AGV
        };
    }

    /// <summary>Reads the fields WCS uses; a value may arrive as a JSON string or number. The hash ignores reqTime and tokenCode, so a repeated request is recognised.</summary>
    private static (RcsCallbackFields Fields, bool Valid, string? Why) Parse(string? body)
    {
        var none = new RcsCallbackFields(null, null, null, null, null, null);
        if (string.IsNullOrWhiteSpace(body)) return (none, false, "The body is empty.");
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return (none, false, "The body is not a JSON object.");
            string? Str(string name) => doc.RootElement.EnumerateObject().FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)) is { Value: { } v } && v.ValueKind is JsonValueKind.String or JsonValueKind.Number
                ? v.ToString() : null;
            var canonical = string.Join("|", doc.RootElement.EnumerateObject().Where(p => !p.Name.Equals("reqTime", StringComparison.OrdinalIgnoreCase) && !p.Name.Equals("tokenCode", StringComparison.OrdinalIgnoreCase))
                .OrderBy(p => p.Name, StringComparer.Ordinal).Select(p => p.Name + "=" + p.Value.GetRawText()));
            var f = new RcsCallbackFields(Str("reqCode"), Str("method"), Str("taskCode"), Str("robotCode"), Str("currentPositionCode"), Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical))).ToLowerInvariant());
            if (string.IsNullOrWhiteSpace(f.ReqCode) || string.IsNullOrWhiteSpace(f.Method) || string.IsNullOrWhiteSpace(f.RobotCode) || string.IsNullOrWhiteSpace(f.TaskCode)) return (f, false, "reqCode, method, robotCode and taskCode are required.");
            if (f.ReqCode.Length > 64 || f.TaskCode.Length > 64 || f.RobotCode.Length > 64 || f.Method.Length > 64) return (f, false, "A field is too long.");
            return (f, true, null);
        }
        catch (JsonException) { return (none, false, "The body is not JSON."); }
    }

    /// <summary>The methods of the API document (5.3.1). Any other method is accepted and recorded, without a meaning.</summary>
    public static bool IsKnownMethod(string? method) => method?.Trim().ToLowerInvariant() is "start" or "outbin" or "end" or "cancel" or "ctu";

    private static bool InRange(IPAddress ip, string rule)
    {
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        var parts = rule.Trim().Split('/');
        if (!IPAddress.TryParse(parts[0], out var net)) return false;
        if (net.IsIPv4MappedToIPv6) net = net.MapToIPv4();
        if (parts.Length == 1) return net.Equals(ip);
        if (!int.TryParse(parts[1], out var bits) || ip.AddressFamily != net.AddressFamily) return false;
        var a = ip.GetAddressBytes(); var b = net.GetAddressBytes();
        if (bits < 0 || bits > a.Length * 8) return false;
        for (var i = 0; i < a.Length && bits > 0; i++, bits -= 8)
        {
            var mask = bits >= 8 ? 0xFF : (0xFF << (8 - bits)) & 0xFF;
            if ((a[i] & mask) != (b[i] & mask)) return false;
        }
        return true;
    }

}
