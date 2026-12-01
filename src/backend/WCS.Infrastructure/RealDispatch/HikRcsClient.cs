using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using WCS.Application.Abstractions;
using WCS.Application.Config;
using WCS.Application.RcsIntegration;
using WCS.Application.RealDispatch;
using WCS.Domain.Common;
using WCS.Domain.Rcs;

namespace WCS.Infrastructure.RealDispatch;

/// <summary>
/// CR-030: the REAL RCS dispatch client (HIKROBOT RCS-2000 API Developer Guide V3.3): genAgvSchedulingTask (5.2.1), continueTask (5.2.2), cancelTask (5.2.3), queryTaskStatus (5.2.15).
/// It is used only when <c>Rcs:RealDispatch:Enabled=true</c>; it is separate from the fleet monitoring client of CR-027 and from the simulator.
///
/// Rules (all from the task statement / CR-028 / the API document):
///  - FAIL CLOSED: without the RCS connection, the location mapping or the process mapping nothing is sent; the call returns a clear rejection. Nothing is generated or guessed.
///  - NO agvCode is sent for a task that has none (the RCS chooses the AMR); the AMR is learned from queryTaskStatus (\"agvCode\" exists when the task has been assigned).
///  - The WCS request code becomes the RCS \"taskCode\" (a task id WCS may set, max 64); the \"reqCode\" (max 32) is derived from it deterministically, so a repeated request keeps the SAME reqCode.
///  - Timeouts, connection errors and \"99\" are UNKNOWN outcomes, never a certain failure. \"6\" (same reqCode, task not completed) means the task exists: accepted.
///  - The token is read from the encrypted RCS connection and sent only as \"tokenCode\"; it is never logged and never part of an error message.
/// Verified only against a mock server that answers like the API document; NOT verified against a real RCS-2000.
/// </summary>
public sealed class HikRcsClient(IServiceScopeFactory scopes, IOptions<RealDispatchOptions> options, IClock clock, ILogger<HikRcsClient> logger, IRcsMessageRecorder recorder) : IRcsClient, WCS.Application.Routing.IRcsSequenceContinue
{
    private static readonly HttpClient Http = new(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5), ConnectTimeout = TimeSpan.FromSeconds(10) }) { Timeout = Timeout.InfiniteTimeSpan };
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull };
    private sealed record Secrets(string? Password, string? Token);
    private sealed record Endpoint(string BaseUrl, string? Token);

    public const string NotReady = "RCS_REAL_NOT_READY";
    public const string MappingMissing = "RCS_MAPPING_MISSING";
    public const string NotConfigured = "RCS_NOT_CONFIGURED";

    private RealDispatchOptions O => options.Value;

    // ------------------------------------------------------------------------------------------------ create
    public Task<RcsCallResult> CreateTaskAsync(RcsCreateTaskRequest request, CancellationToken ct = default) => Guarded("genAgvSchedulingTask", request.RequestCode, () => CreateTaskCoreAsync(request, ct));

    private async Task<RcsCallResult> CreateTaskCoreAsync(RcsCreateTaskRequest request, CancellationToken ct)
    {
        if (GlobalCheck() is { } notReady) return notReady;
        var process = O.ProcessOf(request.Flow);
        if (RealDispatchReadiness.ProcessProblem(request.Flow, process) is { } pp) return Reject(MappingMissing, pp);

        var path = new List<object>();
        foreach (var role in process!.PositionPath)
        {
            var code = role.Equals("Source", StringComparison.OrdinalIgnoreCase) ? request.SourceLocationCode : request.RequestLocationCode;
            if (string.IsNullOrWhiteSpace(code)) return Reject(MappingMissing, $"The {role} location of the task is not known; nothing was sent.");
            var map = O.Locations.TryGetValue(code, out var lm) ? lm : null;
            if (RealDispatchReadiness.LocationProblem(code, map) is { } lp) return Reject(MappingMissing, lp);
            path.Add(new { positionCode = map!.PositionCode, type = map.Type });
        }
        if (request.RequestCode.Length is 0 or > 64) return Reject(MappingMissing, "The request code is empty or longer than 64 characters (taskCode); nothing was sent.");
        if (request.RobotCode is { Length: > 5 }) return Reject(MappingMissing, "The AMR code is longer than 5 characters (agvCode); nothing was sent.");

        var body = Base(ReqCodeOf(request.RequestCode));
        body["taskTyp"] = process.TaskTyp;
        body["positionCodePath"] = path;
        body["taskCode"] = request.RequestCode;                                       // the RCS task id is the WCS request code (queryTaskStatus / callbacks use it)
        if (!string.IsNullOrEmpty(request.RobotCode)) body["agvCode"] = request.RobotCode;   // only a Legacy task names an AMR; RcsManaged sends none
        Opt(body, "podDir", process.PodDir); Opt(body, "podTyp", process.PodTyp); Opt(body, "priority", process.Priority); Opt(body, "taskMode", process.TaskMode);
        return await CreateAndTrackAsync(body, request.RequestCode, process.TaskTyp, request.RobotCode, ct);
    }

    // ------------------------------------------------------------------------------------------------ create (CR-035: configurable routing leg)
    public Task<RcsCallResult> CreateLegTaskAsync(string requestCode, string? robotCode, string sourceLocationCode, string? destinationLocationCode, CancellationToken ct = default) =>
        Guarded("genAgvSchedulingTask", requestCode, () => CreateLegTaskCoreAsync(requestCode, robotCode, sourceLocationCode, destinationLocationCode, ct));

    private async Task<RcsCallResult> CreateLegTaskCoreAsync(string requestCode, string? robotCode, string sourceLocationCode, string? destinationLocationCode, CancellationToken ct)
    {
        if (GlobalCheck() is { } notReady) return notReady;
        var template = O.LegTemplate;
        if (template is null || string.IsNullOrWhiteSpace(template.TaskTyp) || template.PositionPath.Count == 0)
            return Reject(MappingMissing, "No RCS leg template is configured (Rcs:RealDispatch:LegTemplate); nothing was sent.");
        var path = new List<object>();
        foreach (var role in template.PositionPath)
        {
            var code = role.Equals("Source", StringComparison.OrdinalIgnoreCase) ? sourceLocationCode : role.Equals("Destination", StringComparison.OrdinalIgnoreCase) ? destinationLocationCode : null;
            if (string.IsNullOrWhiteSpace(code)) return Reject(MappingMissing, $"The {role} location of the leg is not known; nothing was sent.");
            var map = O.Locations.TryGetValue(code, out var lm) ? lm : null;
            if (RealDispatchReadiness.LocationProblem(code, map) is { } lp) return Reject(MappingMissing, lp);
            path.Add(new { positionCode = map!.PositionCode, type = map.Type });
        }
        if (requestCode.Length is 0 or > 64) return Reject(MappingMissing, "The request code is empty or longer than 64 characters (taskCode); nothing was sent.");
        if (robotCode is { Length: > 5 }) return Reject(MappingMissing, "The AMR code is longer than 5 characters (agvCode); nothing was sent.");
        var body = Base(ReqCodeOf(requestCode));
        body["taskTyp"] = template.TaskTyp;
        body["positionCodePath"] = path;
        body["taskCode"] = requestCode;
        if (!string.IsNullOrEmpty(robotCode)) body["agvCode"] = robotCode;
        Opt(body, "podDir", template.PodDir); Opt(body, "podTyp", template.PodTyp); Opt(body, "priority", template.Priority); Opt(body, "taskMode", template.TaskMode);
        return await CreateAndTrackAsync(body, requestCode, template.TaskTyp, robotCode, ct);
    }

    // ------------------------------------------------------------------------------------------------ CR-083: a leg of a process with an RCS plan
    public Task<RcsCallResult> CreatePlanTaskAsync(string requestCode, string? robotCode, WCS.Application.Routing.RcsPlanDefinition plan, string sourceCode, string destinationCode, CancellationToken ct = default) =>
        Guarded("genAgvSchedulingTask", requestCode, async () =>
        {
            if (GlobalCheck() is { } notReady) return notReady;
            if (requestCode.Length is 0 or > 64) return Reject(MappingMissing, "The request code is empty or longer than 64 characters (taskCode); nothing was sent.");
            if (plan.SendAgvCode && robotCode is { Length: > 5 }) return Reject(MappingMissing, "The AMR code is longer than 5 characters (agvCode); nothing was sent.");
            var body = Base(ReqCodeOf(requestCode));
            body["taskTyp"] = plan.TaskTyp;
            var from = plan.At(WCS.Domain.Routing.LegPhase.Pick, sourceCode); var to = plan.At(WCS.Domain.Routing.LegPhase.Drop, destinationCode);
            body["positionCodePath"] = new object[] { new { positionCode = from.PositionCode, type = from.PositionType }, new { positionCode = to.PositionCode, type = to.PositionType } };
            body["taskCode"] = requestCode;
            if (plan.SendAgvCode && !string.IsNullOrEmpty(robotCode)) body["agvCode"] = robotCode;
            return await CreateAndTrackAsync(body, requestCode, plan.TaskTyp, plan.SendAgvCode ? robotCode : null, ct);
        });

    /// <summary>Whether WCS ever saved a session for this request code, that is whether a create request may have left.</summary>
    public async Task<bool> HasSessionAsync(string requestCode, CancellationToken ct = default) => await IntegrationAsync(s => s.FindSessionAsync(requestCode, ct)) is not null;

    // ------------------------------------------------------------------------------------------------ CR-080: the session of a task
    private async Task<T> IntegrationAsync<T>(Func<RcsIntegrationService, Task<T>> use)
    {
        await using var scope = scopes.CreateAsyncScope();
        return await use(scope.ServiceProvider.GetRequiredService<RcsIntegrationService>());
    }

    private Task IntegrationAsync(Func<RcsIntegrationService, Task> use) => IntegrationAsync(async s => { await use(s); return 0; });

    /// <summary>The session is saved before the request leaves; the task id of the answer ("data") is kept as the official RCS task id. Without an id in the answer the supplied taskCode is returned, unconfirmed.</summary>
    private async Task<RcsCallResult> CreateAndTrackAsync(Dictionary<string, object?> body, string requestCode, string taskTyp, string? agvCode, CancellationToken ct)
    {
        try { await IntegrationAsync(s => s.BeginCreateAsync(requestCode, (string)body["reqCode"]!, taskTyp, agvCode, ct)); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "The RCS session of {RequestCode} could not be saved; genAgvSchedulingTask was not sent. {EventCode}", requestCode, "RCS_SESSION_NOT_SAVED");
            return new RcsCallResult(RcsCallOutcome.Unknown, null, "RCS_SESSION_NOT_SAVED: nothing was sent");
        }
        var answer = await SendAsync("genAgvSchedulingTask", body, requestCode, ct);
        string? returned = null;
        if (answer.Doc is { } doc)
        {
            using (doc) returned = Str(doc.RootElement, "data")?.Trim();
            if (returned is { Length: 0 or > 64 }) returned = null;
        }
        try { await IntegrationAsync(s => s.RecordCreateAsync(requestCode, answer.Outcome, returned, CancellationToken.None)); }
        catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogError(ex, "The create answer of {RequestCode} could not be saved. {EventCode}", requestCode, "RCS_SESSION_NOT_SAVED"); }
        return answer.Outcome == RcsCallOutcome.Accepted ? new RcsCallResult(RcsCallOutcome.Accepted, returned ?? requestCode, null) : new RcsCallResult(answer.Outcome, null, answer.Message);
    }

    // ------------------------------------------------------------------------------------------------ continue
    /// <summary>
    /// CR-080: ONE logical request per task and destination, kept in the outbox. It is sent at most once by WCS itself: a repeated call returns the stored result and sends nothing.
    /// A rejected or unknown result is never retried automatically; an Admin may send the same request (same reqCode) again. The taskCode is the confirmed RCS task id of the session.
    /// </summary>
    public Task<RcsCallResult> ContinueTaskAsync(string requestCode, string? rcsTaskCode, string destinationLocationCode, CancellationToken ct = default)
    {
        var destination = destinationLocationCode ?? "";
        var map = O.Locations.TryGetValue(destination, out var lm) ? lm : null;
        return ContinueCoreAsync(requestCode, destination, null, ReqCodeOf($"{requestCode}|continue|{destination}"),
            RealDispatchReadiness.LocationProblem(destination, map) is { } lp ? Reject(MappingMissing, lp) : null,
            body => body["nextPositionCode"] = new { positionCode = map!.PositionCode, type = map.Type }, ct);
    }

    /// <summary>CR-083: continueTask of one sub task: taskCode and taskSeq, no nextPositionCode. Sent at most once per sub task, like every continueTask.</summary>
    public Task<RcsCallResult> ContinueSequenceAsync(string requestCode, string taskSeq, string stationCode, CancellationToken ct = default)
    {
        var key = WCS.Application.Routing.RcsPlanHandshake.TriggerPrefix + taskSeq;
        return ContinueCoreAsync(requestCode, stationCode, key, ReqCodeOf($"{requestCode}|{key}"), null, body => body["taskSeq"] = taskSeq, ct);
    }

    private async Task<RcsCallResult> ContinueCoreAsync(string requestCode, string destination, string? triggerKey, string newReqCode, RcsCallResult? mappingProblem,
        Action<Dictionary<string, object?>> fill, CancellationToken ct)
    {
        var problem = GlobalCheck() ?? mappingProblem ?? (await EndpointProblemAsync(ct) is { } ep ? new RcsCallResult(RcsCallOutcome.Rejected, null, ep) : null);
        if (problem is not null)
        {   // nothing was sent: the request stays Pending with the reason
            var isNew = await IntegrationAsync(s => s.BlockContinueAsync(requestCode, destination, problem.Message!, ct, triggerKey));
            if (isNew || await IntegrationAsync(s => s.FindSessionAsync(requestCode, ct)) is null) await NotSentAsync("continueTask", requestCode, problem.Message!);
            return problem;
        }
        var claim = await IntegrationAsync(s => s.ClaimContinueAsync(requestCode, destination, newReqCode, ct, triggerKey));
        if (claim.Request is not { } row)
        {
            const string why = "RCS_SESSION_MISSING: WCS holds no RCS session for this task; nothing was sent.";
            await NotSentAsync("continueTask", requestCode, why);
            return new RcsCallResult(RcsCallOutcome.Rejected, null, why);
        }
        if (!claim.Send)
        {
            if (claim.BlockChanged) await NotSentAsync("continueTask", requestCode, row.BlockReason!);
            return row.State switch
            {
                RcsContinueState.Accepted or RcsContinueState.Confirmed => new RcsCallResult(RcsCallOutcome.Accepted, row.RcsTaskId, null),
                RcsContinueState.Rejected => new RcsCallResult(RcsCallOutcome.Rejected, null, row.ResponseMessage),
                _ => new RcsCallResult(RcsCallOutcome.Unknown, null, row.BlockReason ?? row.ResponseMessage ?? $"continueTask is {row.State}; it is not sent again"),
            };
        }
        var body = Base(row.ReqCode!);
        body["taskCode"] = row.RcsTaskId;                                             // only ONE identifier (taskCode is the recommended one, 5.2.2)
        fill(body);
        var answer = await SendAsync("continueTask", body, requestCode, ct);
        var outcome = answer.Outcome; var message = answer.Message;
        if (answer.Doc is { } doc)
        {
            using (doc)
                if (Str(doc.RootElement, "reqCode") is { Length: > 0 } echoed && echoed != row.ReqCode)
                { outcome = RcsCallOutcome.Unknown; message = "continueTask: the answer carries another reqCode"; }
        }
        var state = outcome switch { RcsCallOutcome.Accepted => RcsContinueState.Accepted, RcsCallOutcome.Rejected => RcsContinueState.Rejected, _ => RcsContinueState.Unknown };
        await IntegrationAsync(s => s.RecordContinueAsync(row.Id, state, answer.Code, message, answer.HttpStatus, CancellationToken.None));
        return outcome == RcsCallOutcome.Accepted ? new RcsCallResult(outcome, row.RcsTaskId, null) : new RcsCallResult(outcome, null, message);
    }

    // ------------------------------------------------------------------------------------------------ cancel
    public Task<RcsCallResult> CancelTaskAsync(string requestCode, string? rcsTaskCode, CancellationToken ct = default) => Guarded("cancelTask", requestCode, () => CancelTaskCoreAsync(requestCode, rcsTaskCode, ct));

    private async Task<RcsCallResult> CancelTaskCoreAsync(string requestCode, string? rcsTaskCode, CancellationToken ct)
    {
        if (GlobalCheck() is { } notReady) return notReady;
        var body = Base(ReqCodeOf($"{requestCode}|cancel"));
        body["taskCode"] = string.IsNullOrWhiteSpace(rcsTaskCode) ? requestCode : rcsTaskCode;   // by task id: the task is cancelled, never "the AMR is freed" (agvCode would take precedence)
        Opt(body, "forceCancel", O.CancelMode);
        return await PostAsync("cancelTask", body, requestCode, ct);
    }

    // ------------------------------------------------------------------------------------------------ query
    public async Task<(RcsTaskStatus Status, string? RcsTaskCode)> QueryTaskStatusAsync(string requestCode, CancellationToken ct = default)
    {
        var info = await QueryTaskAsync(requestCode, ct);
        return (info.Status, info.RcsTaskCode);
    }

    public async Task<RcsTaskInfo> QueryTaskAsync(string requestCode, CancellationToken ct = default)
    {
        var unknown = new RcsTaskInfo(RcsTaskStatus.Unknown, null, null);
        if (GlobalCheck() is not null) return unknown;                               // a read that cannot be made is inconclusive, never "not found"
        var session = await IntegrationAsync(s => s.FindSessionAsync(requestCode, ct));
        var known = session?.RcsTaskId ?? requestCode;                                // CR-080: ask by the official RCS task id when there is one
        var body = Base(Guid.NewGuid().ToString("N"));                               // a polling query is a new request each time
        body["taskCodes"] = new[] { known };
        var answer = await SendAsync("queryTaskStatus", body, requestCode, ct, aliasCode: known);
        var doc = answer.Doc;
        if (answer.Outcome != RcsCallOutcome.Accepted || doc is null) { doc?.Dispose(); return unknown; }
        using (doc)
        {
            if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array) return unknown;
            foreach (var item in data.EnumerateArray())
            {
                var code = Str(item, "taskCode");
                if (code is null || (code != known && code != requestCode)) continue;
                var agv = Str(item, "agvCode");
                if (session is not null && session.RcsTaskId is null) await IntegrationAsync(s => s.ConfirmByQueryAsync(requestCode, code, CancellationToken.None));
                return new RcsTaskInfo(MapStatus(Str(item, "taskStatus")), code, string.IsNullOrWhiteSpace(agv) ? null : agv.Trim());
            }
            return new RcsTaskInfo(RcsTaskStatus.NotFound, null, null);              // the RCS answered and does not know the task
        }
    }

    /// <summary>The AMR status of one robot is not an operation of the dispatch client (fleet monitoring is CR-027): no answer.</summary>
    public Task<RcsAgvStatus?> QueryAgvStatusAsync(string robotCode, CancellationToken ct = default) => Task.FromResult<RcsAgvStatus?>(null);

    /// <summary>
    /// queryTaskStatus "taskStatus" (5.2.15): 0 sending exception, 1 created, 2 executing, 3 sending, 4 canceling, 5 canceled, 6 resending, 9 completed, 10 interrupted. The in-between values
    /// (sending / resending) are "created, not executing yet"; an exception or an unknown value is inconclusive. (Vendor question 7b: which values are final.)
    /// </summary>
    public static RcsTaskStatus MapStatus(string? s) => s?.Trim() switch
    {
        "1" or "3" or "6" => RcsTaskStatus.Created,
        "2" => RcsTaskStatus.Executing,
        "4" => RcsTaskStatus.Cancelling,
        "5" => RcsTaskStatus.Cancelled,
        "9" => RcsTaskStatus.Completed,
        "10" => RcsTaskStatus.Interrupted,
        _ => RcsTaskStatus.Unknown,                                                  // "0" sending exception and anything undefined
    };

    // ------------------------------------------------------------------------------------------------ plumbing
    private RcsCallResult? GlobalCheck()
    {
        var problems = RealDispatchReadiness.GlobalProblems(O);
        return problems.Count == 0 ? null : Reject(NotReady, string.Join(" ", problems));
    }

    private static RcsCallResult Reject(string code, string message) => new(RcsCallOutcome.Rejected, null, $"{code}: {message}");

    private async Task<RcsCallResult> PostAsync(string api, Dictionary<string, object?> body, string requestCode, CancellationToken ct)
    {
        var answer = await SendAsync(api, body, requestCode, ct);
        answer.Doc?.Dispose();
        return answer.Outcome == RcsCallOutcome.Accepted ? new RcsCallResult(RcsCallOutcome.Accepted, requestCode, null) : new RcsCallResult(answer.Outcome, null, answer.Message);
    }

    private sealed record Answer(RcsCallOutcome Outcome, JsonDocument? Doc, string? Message, string? Code = null, int? HttpStatus = null);

    private Task NotSentAsync(string api, string requestCode, string message) => recorder.RecordAsync(new RcsMessageEntry(WCS.Domain.Rcs.ExecutionMode.Real, RcsMessageDirection.Out, TypeOf(api), RealProtocol, requestCode, HttpMethod: "POST", Result: "NotSent",
        ErrorCode: message.Contains(':') ? message[..message.IndexOf(':')] : "NOT_SENT", ErrorMessage: message), CancellationToken.None);

    private const string RealProtocol = "HIK RCS-2000 HTTP";
    /// <summary>queryTaskStatus is polled continuously: its OUT / IN pair is recorded only when the answer differs from the last recorded one for that request code (first answer, status change, new AMR, or a failure that differs from the previous one).</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> _lastQuery = new();

    private static string QueryKey(JsonDocument doc, string requestCode, string? aliasCode)
    {
        if (doc.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array)
            foreach (var item in data.EnumerateArray())
                if (Str(item, "taskCode") is { } c && (c == requestCode || c == aliasCode)) return $"Accepted|{Str(item, "taskStatus")}|{Str(item, "agvCode")}";
        return "Accepted|none";
    }
    private static string TypeOf(string api) => api switch { "genAgvSchedulingTask" => "Create Task", "continueTask" => "Continue Task", "cancelTask" => "Cancel Task", "queryTaskStatus" => "Query Task Status", _ => api };

    /// <summary>CR-038: a call that was REFUSED BEFORE any network use (RCS not ready, mapping missing) is recorded as "NotSent" so the operator sees why nothing went out.</summary>
    private async Task<RcsCallResult> Guarded(string api, string requestCode, Func<Task<RcsCallResult>> core)
    {
        var r = await core();
        if (r.Outcome == RcsCallOutcome.Rejected && r.Message is { } m && (m.StartsWith(NotReady + ":", StringComparison.Ordinal) || m.StartsWith(MappingMissing + ":", StringComparison.Ordinal)))
            await recorder.RecordAsync(new RcsMessageEntry(WCS.Domain.Rcs.ExecutionMode.Real, RcsMessageDirection.Out, TypeOf(api), RealProtocol, requestCode, HttpMethod: "POST", Result: "NotSent",
                ErrorCode: m[..m.IndexOf(':')], ErrorMessage: m), CancellationToken.None);
        return r;
    }

    /// <summary>One POST. Accepted = code "0" only (CR-085); Rejected = code "1" (or a configuration problem); Unknown = timeout, connection error, HTTP error, "6", "99", an unreadable or unexpected answer.
    /// CR-038: the request (WITHOUT the token) and the answer are recorded exactly as exchanged; a failure is recorded as what it was (timeout, connection error, HTTP error, RCS code).</summary>
    private async Task<Answer> SendAsync(string api, Dictionary<string, object?> body, string requestCode, CancellationToken ct, bool record = true, string? aliasCode = null)
    {
        var ep = await ResolveAsync(ct);
        if (ep.Error is not null)
        {
            if (record) await recorder.RecordAsync(new RcsMessageEntry(WCS.Domain.Rcs.ExecutionMode.Real, RcsMessageDirection.Out, TypeOf(api), RealProtocol, requestCode, HttpMethod: "POST", Result: "NotSent",
                ErrorCode: NotConfigured, ErrorMessage: ep.Error), CancellationToken.None);
            return new(RcsCallOutcome.Rejected, null, ep.Error);
        }
        var requestJson = JsonSerializer.Serialize(body, Json);   // the body as built: the token is added below and is never part of the record
        if (!string.IsNullOrEmpty(ep.Value!.Token)) body["tokenCode"] = ep.Value.Token;
        var url = $"{ep.Value.BaseUrl}{O.ServicePath.TrimEnd('/')}/{api}";
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(Math.Max(1, O.TimeoutSeconds)));
        var isQuery = api == "queryTaskStatus";
        var outEntry = new RcsMessageEntry(WCS.Domain.Rcs.ExecutionMode.Real, RcsMessageDirection.Out, TypeOf(api), RealProtocol, requestCode, url, "POST", Payload: requestJson, Result: "Sent");
        if (record && !isQuery) await recorder.RecordAsync(outEntry, CancellationToken.None);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        async Task In(int? status, string? text, string result, string? code, string? message, string? key = null)
        {
            if (!record) return;
            if (isQuery)
            {
                var k = key ?? result;
                if (_lastQuery.TryGetValue(requestCode, out var prev) && prev == k) return;   // nothing new since the last recorded answer
                if (_lastQuery.Count > 2000) _lastQuery.Clear();
                _lastQuery[requestCode] = k;
                await recorder.RecordAsync(outEntry, CancellationToken.None);
            }
            await recorder.RecordAsync(new RcsMessageEntry(WCS.Domain.Rcs.ExecutionMode.Real, RcsMessageDirection.In, TypeOf(api) + " Response", RealProtocol, requestCode, url, "POST", status, text, result, code, message, DurationMs: sw.ElapsedMilliseconds), CancellationToken.None);
        }
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, url) { Content = new StringContent(JsonSerializer.Serialize(body, Json), Encoding.UTF8, "application/json") };
            using var res = await Http.SendAsync(req, cts.Token);
            var text = await res.Content.ReadAsStringAsync(cts.Token);
            if (!res.IsSuccessStatusCode)
            {
                await In((int)res.StatusCode, text, "HttpError", "HTTP_" + (int)res.StatusCode, $"{api}: HTTP {(int)res.StatusCode}");
                return new(RcsCallOutcome.Unknown, null, $"{api}: HTTP {(int)res.StatusCode}", HttpStatus: (int)res.StatusCode);
            }
            JsonDocument doc;
            try { doc = JsonDocument.Parse(text); }
            catch (JsonException)
            {
                await In((int)res.StatusCode, text, "Unknown", "RCS_NOT_JSON", $"{api}: the answer is not JSON");
                return new(RcsCallOutcome.Unknown, null, $"{api}: the answer is not JSON", HttpStatus: (int)res.StatusCode);
            }
            var code = Str(doc.RootElement, "code");
            var message = Str(doc.RootElement, "message");
            switch (code)
            {
                case "0": await In((int)res.StatusCode, text, "Accepted", "RCS_CODE_" + code, message, isQuery ? QueryKey(doc, requestCode, aliasCode) : null); return new(RcsCallOutcome.Accepted, doc, null, code, (int)res.StatusCode);
                case "1": doc.Dispose(); await In((int)res.StatusCode, text, "Rejected", "RCS_CODE_1", message); return new(RcsCallOutcome.Rejected, null, $"{api}: the RCS refused (code 1): {Trim(message)}", code, (int)res.StatusCode);
                default: doc.Dispose(); await In((int)res.StatusCode, text, "Unknown", "RCS_CODE_" + Trim(code), message); return new(RcsCallOutcome.Unknown, null, $"{api}: the RCS answered code {Trim(code)}: {Trim(message)}", Trim(code), (int)res.StatusCode);   // CR-085: also "6" (request number already exists: NOT a success, seen on the real RCS), "99" unknown error, or an undefined code
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { await In(null, null, "Timeout", "RCS_TIMEOUT", $"The RCS did not answer within {O.TimeoutSeconds} s"); return new(RcsCallOutcome.Unknown, null, $"{api}: the RCS did not answer within {O.TimeoutSeconds} s"); }
        catch (HttpRequestException ex) { await In(null, null, "ConnectionError", "RCS_CONNECTION_ERROR", ex.GetType().Name); return new(RcsCallOutcome.Unknown, null, $"{api}: connection error ({ex.GetType().Name})"); }
    }

    /// <summary>CR-038: null when the RCS connection (host, port, token) is usable; otherwise why not. Reads the saved connection only: nothing is sent.</summary>
    public async Task<string?> EndpointProblemAsync(CancellationToken ct = default) => (await ResolveAsync(ct)).Error;

    private async Task<(Endpoint? Value, string? Error)> ResolveAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var settings = scope.ServiceProvider.GetRequiredService<IConnectionSettingRepository>();
        var protector = scope.ServiceProvider.GetRequiredService<ISecretProtector>();
        var s = await settings.GetAsync(ConnectionKind.Rcs, ct);
        if (s is null || !s.Enabled) return (null, $"{NotConfigured}: the RCS connection is not saved or is switched off.");
        RcsSettings? r;
        try { r = JsonSerializer.Deserialize<RcsSettings>(s.SettingsJson, new JsonSerializerOptions(JsonSerializerDefaults.Web)); } catch (JsonException) { r = null; }
        if (r is null || string.IsNullOrWhiteSpace(r.Host)) return (null, $"{NotConfigured}: the RCS address (host) is not set.");
        var port = O.Port > 0 ? O.Port : r.Port ?? 0;
        if (port is < 1 or > 65535) return (null, $"{NotConfigured}: the RCS port is not set (RCS connection or Rcs:RealDispatch:Port).");
        string? token = null;
        if (r.AuthMode == ConnectionOptions.AuthToken)
        {
            if (string.IsNullOrEmpty(s.ProtectedSecrets)) return (null, $"{NotConfigured}: the RCS connection uses a token but none is stored.");
            try { token = JsonSerializer.Deserialize<Secrets>(protector.Unprotect(s.ProtectedSecrets), new JsonSerializerOptions(JsonSerializerDefaults.Web))?.Token; }
            catch (Exception ex) when (ex is JsonException or CryptographicException) { return (null, $"{NotConfigured}: the stored RCS token cannot be read; enter it again."); }
            if (string.IsNullOrEmpty(token)) return (null, $"{NotConfigured}: the RCS connection uses a token but none is stored.");
        }
        var scheme = Uri.TryCreate(r.BaseUrl, UriKind.Absolute, out var b) && b.Scheme == Uri.UriSchemeHttps ? "https" : "http";
        return (new Endpoint($"{scheme}://{r.Host.Trim()}:{port}", token), null);
    }

    private Dictionary<string, object?> Base(string reqCode)
    {
        var d = new Dictionary<string, object?> { ["reqCode"] = reqCode, ["reqTime"] = clock.UtcNow.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss") };
        if (!string.IsNullOrEmpty(O.ClientCode)) d["clientCode"] = O.ClientCode;
        return d;
    }

    private static void Opt(Dictionary<string, object?> d, string key, string? value) { if (!string.IsNullOrEmpty(value)) d[key] = value; }

    /// <summary>"reqCode" is at most 32 characters and must be the SAME when a request is repeated: the WCS code itself when it fits, else a fixed hash of it (never random).</summary>
    public static string ReqCodeOf(string key) => key.Length <= 32 ? key : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..32].ToLowerInvariant();

    private static string? Str(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) ? v.ValueKind is JsonValueKind.String ? v.GetString() : v.ValueKind == JsonValueKind.Number ? v.ToString() : null : null;
    private static string Trim(string? s) => s is null ? "" : s.Length > 100 ? s[..100] : s;
}
