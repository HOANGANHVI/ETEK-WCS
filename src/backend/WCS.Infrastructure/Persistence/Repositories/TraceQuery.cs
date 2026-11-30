using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using WCS.Application.Abstractions;
using WCS.Domain.Rcs;
using WCS.Domain.RcsDiagnostics;
using WCS.Domain.Routing;

namespace WCS.Infrastructure.Persistence.Repositories;

/// <summary>
/// CR-080: merges the histories WCS already keeps (task history, routing events, RCS messages, callback inbox, continue requests, data changes, inventory ledger, PLC logs, audit, system log)
/// into one timeline of a transport order or task. Links are made by identifiers only; PLC lines that carry no identifier are linked by station and time and marked as such. A robot code never links anything.
/// </summary>
internal sealed class TraceQuery(WcsDbContext db) : ITraceQuery
{
    private const int PerSource = 800;
    private const int Max = 3000;

    private sealed record Station(string Code, string? PlcId, Guid? LegId, Guid? TransactionId, DateTimeOffset From, DateTimeOffset To);
    private sealed record Scope(string OwnerType, Guid OwnerId, HashSet<Guid> Owners, HashSet<Guid> LegIds, List<string> RequestCodes, string? CorrelationId, List<Station> Stations, Guid? EntityId);

    public async Task<Timeline?> ForOrderAsync(Guid orderId, DateTimeOffset? from, DateTimeOffset? to, CancellationToken ct)
    {
        var order = await db.TransportOrders.AsNoTracking().Include(o => o.Legs).FirstOrDefaultAsync(o => o.Id == orderId, ct);
        if (order is null) return null;
        var txs = await db.StationTransactions.AsNoTracking().Where(s => s.OrderId == orderId).ToListAsync(ct);
        var legs = order.Legs.Select(l => l.Id).ToHashSet();
        var owners = new HashSet<Guid>(legs) { orderId };
        var margin = TimeSpan.FromSeconds(2);
        var stations = txs.Select(s => new Station(s.LocationCode, s.PlcId, s.LegId, s.Id, s.CreatedAt - margin, (s.FinishedAt ?? DateTimeOffset.MaxValue.AddDays(-1)) + margin)).ToList();
        var scope = new Scope("Order", orderId, owners, legs, order.Legs.Select(l => l.AgvRequestCode).ToList(), order.CorrelationId, stations, orderId);
        var events = new List<TraceEvent>();

        foreach (var e in await db.RoutingEvents.AsNoTracking().Where(e => e.OrderId == orderId).OrderByDescending(e => e.OccurredAt).Take(PerSource).ToListAsync(ct))
            events.Add(new($"route:{e.Id}", e.OccurredAt, CategoryOf(e.Kind), e.Source, null, e.Kind, e.Detail ?? "", null, LevelOf(e.Kind), e.LegId, null, e.TransactionId));
        foreach (var s in txs)
            events.Add(new($"station:{s.Id}", s.CreatedAt, "Wcs", "WCS", null, "STATION_TRANSACTION", $"{s.Operation} at {s.LocationCode} ({s.PlcId})", s.State.ToString(), "info", s.LegId, null, s.Id));
        return await CompleteAsync(scope, events, from, to, ct);
    }

    public async Task<Timeline?> ForTaskAsync(Guid taskId, DateTimeOffset? from, DateTimeOffset? to, CancellationToken ct)
    {
        var task = await db.Tasks.AsNoTracking().Include(t => t.History).FirstOrDefaultAsync(t => t.Id == taskId, ct);
        if (task is null) return null;
        var ids = new[] { task.SourceLocationId, (Guid?)task.RequestLocationId, task.DestinationLocationId }.Where(i => i is not null).Select(i => i!.Value).ToList();
        var codes = await db.Locations.AsNoTracking().Where(l => ids.Contains(l.Id)).Select(l => l.Code).ToListAsync(ct);
        var ports = await db.PlcStations.AsNoTracking().Where(p => codes.Contains(p.Id)).Select(p => p.Id).ToListAsync(ct);
        var stations = ports.Distinct().Select(code => new Station(code, null, null, null, task.CreatedAt, task.FinishedAt ?? DateTimeOffset.MaxValue.AddDays(-1))).ToList();
        var scope = new Scope("Task", taskId, [taskId], [], [task.RcsRequestCode], task.CorrelationId, stations, taskId);
        var events = task.History.Select(h => new TraceEvent($"task:{h.Id}", h.OccurredAt, CategoryOf(h.EventName), h.Source, null, h.EventName,
            h.Detail ?? (h.ToState is { } s && h.FromState != s ? $"{h.FromState} -> {s}" : ""), h.ToState?.ToString(), LevelOf(h.EventName), null, null, null)).ToList();
        return await CompleteAsync(scope, events, from, to, ct);
    }

    private async Task<Timeline> CompleteAsync(Scope scope, List<TraceEvent> events, DateTimeOffset? from, DateTimeOffset? to, CancellationToken ct)
    {
        var codes = scope.RequestCodes;
        var sessions = await db.RcsTaskSessions.AsNoTracking().Where(s => codes.Contains(s.RequestCode)).ToListAsync(ct);
        var sessionIds = sessions.Select(s => s.Id).ToList();
        var taskCodes = codes.Concat(sessions.Where(s => s.RcsTaskId != null).Select(s => s.RcsTaskId!)).Distinct().ToList();
        Guid? LegOf(Guid? owner) => owner is { } o && scope.LegIds.Contains(o) ? o : null;
        Guid? LegOfSession(Guid? id) => LegOf(sessions.FirstOrDefault(s => s.Id == id)?.OwnerId);

        foreach (var s in sessions)
            events.Add(new($"session:{s.Id}", s.CreatedAt, "Wcs", "WCS", null, "RCS_SESSION", $"taskCode {s.RequestCode}" + (s.RcsTaskId is null ? " (RCS task id not confirmed)" : $", RCS task id {s.RcsTaskId}") + (s.Note is null ? "" : $". {s.Note}"),
                s.State.ToString(), s.State is RcsSessionState.CreateUnknown or RcsSessionState.CreateRejected or RcsSessionState.RcsCancelled or RcsSessionState.RcsInterrupted ? "warning" : "info", LegOf(s.OwnerId), s.Id, null));

        var continues = await db.RcsContinueRequests.AsNoTracking().Where(c => sessionIds.Contains(c.SessionId)).ToListAsync(ct);
        foreach (var c in continues)
            events.Add(new($"continue:{c.Id}", c.CreatedAt, "Trigger", c.ResolvedBy is null ? "WCS" : "Operator", "WcsToRcs", "CONTINUE_REQUEST",
                $"Trigger \"{c.TriggerKey}\" ({(c.ResolvedBy is null ? "automatic" : "decided by " + c.ResolvedBy)}), reqCode {c.ReqCode ?? "-"}" + (c.BlockReason is null ? "" : $". Not sent: {c.BlockReason}") + (c.ResponseMessage is null ? "" : $". {c.ResponseMessage}"),
                c.State.ToString(), c.IsHeld ? "error" : c.BlockReason is null ? "info" : "warning", LegOfSession(c.SessionId), c.SessionId, null));

        var callbacks = await db.RcsCallbackLog.AsNoTracking().Where(c => (c.SessionId != null && sessionIds.Contains(c.SessionId.Value)) || (c.TaskCode != null && taskCodes.Contains(c.TaskCode)))
            .OrderByDescending(c => c.ReceivedAt).Take(PerSource).ToListAsync(ct);
        foreach (var c in callbacks)
            events.Add(new($"callback:{c.Id}", c.ReceivedAt, "RcsCallback", "RCS", "RcsToWcs", c.Method ?? "agvCallback",
                $"at {c.PositionCode ?? "-"}, robot {c.RobotCode ?? "-"}, reqCode {c.ReqCode ?? "-"}" + (c.DuplicateCount > 0 ? $", repeated {c.DuplicateCount}x" : "") + (c.State == RcsCallbackState.Applied ? ", changed the task" : ", changed nothing") + (c.ErrorMessage is null ? "" : $". {c.ErrorMessage}"),
                c.State.ToString(), c.State is RcsCallbackState.Applied or RcsCallbackState.Ignored or RcsCallbackState.Unclassified ? "info" : "warning", LegOfSession(c.SessionId), c.SessionId, null));

        var ownerId = scope.OwnerId;
        var messages = await db.RcsMessages.AsNoTracking().Where(m => m.TaskId == ownerId || (m.RequestCode != null && codes.Contains(m.RequestCode)) || (m.RcsTaskCode != null && taskCodes.Contains(m.RcsTaskCode)))
            .OrderByDescending(m => m.CreatedAt).Take(PerSource).ToListAsync(ct);
        foreach (var m in messages)
        {
            var callback = m.MessageType.StartsWith("AGV Callback", StringComparison.Ordinal);
            if (callback && callbacks.Count > 0 && m.Result != "Duplicate") continue;   // the inbox row is the line of the callback; every repeat stays visible here
            var category = callback || m.MessageType.StartsWith("Simulated AGV", StringComparison.Ordinal) ? "RcsCallback" : m.Direction == RcsMessageDirection.Out ? "RcsRequest" : "RcsResponse";
            events.Add(new($"rcs:{m.Id}", m.CreatedAt, category, m.Mode == ExecutionMode.Simulator ? "Simulator" : "RCS", m.Direction == RcsMessageDirection.Out ? "WcsToRcs" : "RcsToWcs", m.MessageType,
                (m.HttpStatusCode is { } http ? $"HTTP {http}. " : "") + (m.DurationMs is { } d ? $"{d} ms. " : "") + (m.ErrorMessage ?? m.Endpoint ?? ""), m.Result,
                m.ErrorCode is null ? "info" : "warning", null, sessions.FirstOrDefault(s => s.RequestCode == m.RequestCode)?.Id, null));
        }

        var transactionIds = scope.Stations.Where(s => s.TransactionId != null).Select(s => s.TransactionId!.Value).ToList();
        var entityIds = scope.Owners.Concat(sessionIds).Concat(continues.Select(c => c.Id)).Concat(transactionIds).ToList();
        var owners = scope.Owners.ToList();
        foreach (var d in await db.DataChanges.AsNoTracking().Where(d => (d.OwnerId != null && owners.Contains(d.OwnerId.Value)) || entityIds.Contains(d.EntityId)).OrderByDescending(d => d.Seq).Take(PerSource).ToListAsync(ct))
            events.Add(new($"change:{d.Id}", d.OccurredAt, "DataChange", d.Source, null, $"{d.EntityType} {d.ChangeType}", Describe(d.ChangesJson) + (d.Actor is null ? "" : $" — {d.Actor}"), d.ChangeType, "info",
                d.EntityType == "TransportLeg" ? d.EntityId : LegOf(d.OwnerId), null, d.EntityType == "StationTransaction" ? d.EntityId : null));

        var ledger = await db.InventoryTransactions.AsNoTracking().Where(i => i.TaskId != null && owners.Contains(i.TaskId.Value)).OrderByDescending(i => i.OccurredAt).Take(PerSource).ToListAsync(ct);
        var places = await db.Locations.AsNoTracking().ToDictionaryAsync(l => l.Id, l => l.Code, ct);
        string Place(Guid? id) => id is { } p && places.TryGetValue(p, out var code) ? code : "-";
        foreach (var i in ledger)
            events.Add(new($"ledger:{i.Id}", i.OccurredAt, "DataChange", i.Source.ToString(), null, i.EventType.ToString(), $"rack {i.RackId?.ToString()[..8] ?? "-"}: {i.StatusBefore} -> {i.StatusAfter}, {Place(i.FromLocationId)} -> {Place(i.ToLocationId)}" + (i.UserName is null ? "" : $" — {i.UserName}"),
                null, "info", LegOf(i.TaskId), null, null));

        await PlcAsync(scope, events, ct);

        var auditIds = entityIds.Select(i => i.ToString()).ToList();
        foreach (var a in await db.AuditLog.AsNoTracking().Where(a => a.TargetId != null && auditIds.Contains(a.TargetId)).OrderByDescending(a => a.OccurredAt).Take(200).ToListAsync(ct))
            events.Add(new($"audit:{a.Id}", a.OccurredAt, "Wcs", "Operator", null, a.Action, $"{a.Actor}: {a.Detail}", a.Result.ToString(), a.Result.ToString() == "Success" ? "info" : "warning", null, null, null));

        if (scope.CorrelationId is { Length: > 0 } correlation)
            foreach (var s in await db.SystemLog.AsNoTracking().Where(s => s.CorrelationId == correlation && (s.Level == "Warning" || s.Level == "Error" || s.Level == "Fatal" || s.Level == "Critical")).OrderByDescending(s => s.OccurredAt).Take(200).ToListAsync(ct))
                events.Add(new($"log:{s.Id}", s.OccurredAt, "Problem", s.Source, null, s.EventCode ?? s.Category, s.Message.Length > 300 ? s.Message[..300] : s.Message, s.Level, s.Level == "Warning" ? "warning" : "error", null, null, null));

        var filtered = events.Where(e => (from is null || e.At >= from) && (to is null || e.At <= to)).OrderBy(e => e.At).ToList();
        var truncated = filtered.Count > Max;
        if (truncated) filtered = filtered.Skip(filtered.Count - Max).ToList();
        var identifiers = new Dictionary<string, IReadOnlyList<string>>
        {
            [scope.OwnerType == "Order" ? "orderId" : "taskId"] = [scope.OwnerId.ToString()],
            ["legIds"] = scope.LegIds.Select(i => i.ToString()).ToList(),
            ["sessionIds"] = sessionIds.Select(i => i.ToString()).ToList(),
            ["wcsTaskCodes"] = codes,
            ["rcsTaskIds"] = sessions.Where(s => s.RcsTaskId != null).Select(s => s.RcsTaskId!).ToList(),
            ["reqCodes"] = sessions.Select(s => s.CreateReqCode).Concat(continues.Where(c => c.ReqCode != null).Select(c => c.ReqCode!)).Concat(callbacks.Where(c => c.ReqCode != null).Select(c => c.ReqCode!)).Distinct().ToList(),
            ["robotCodes"] = callbacks.Where(c => c.RobotCode != null).Select(c => c.RobotCode!).Distinct().ToList(),
            ["stationTransactions"] = transactionIds.Select(i => i.ToString()).ToList(),
        };
        return new Timeline(scope.OwnerType, scope.OwnerId, identifiers, filtered, truncated);
    }

    private async Task PlcAsync(Scope scope, List<TraceEvent> events, CancellationToken ct)
    {
        var orderTag = scope.OwnerId.ToString();
        if (scope.Stations.Count == 0) return;
        var codes = scope.Stations.Select(s => s.Code).Distinct().ToList();
        var start = scope.Stations.Min(s => s.From); var end = scope.Stations.Max(s => s.To);
        var rows = await db.PlcCommLog.AsNoTracking().Where(p => p.StationId != null && codes.Contains(p.StationId) && p.OccurredAt >= start && p.OccurredAt <= end).OrderByDescending(p => p.OccurredAt).Take(PerSource).ToListAsync(ct);
        foreach (var p in rows)
        {
            if (scope.Stations.FirstOrDefault(s => s.Code == p.StationId && p.OccurredAt >= s.From && p.OccurredAt <= s.To) is not { } at) continue;
            var tagged = Arg(p.DetailsJson, "orderId");
            if (tagged is { Length: > 0 } && !string.Equals(tagged, orderTag, StringComparison.OrdinalIgnoreCase)) continue;   // the line says it belongs to another order
            var direction = Arg(p.DetailsJson, "direction");
            var category = p.Event.StartsWith("WRITE", StringComparison.Ordinal) || direction == "WcsToPlc" ? "PlcWrite" : p.Event is "IO_VALUE_CHANGED" or "SIM_SIGNAL" ? "PlcSignal" : "PlcRead";
            events.Add(new($"plc:{p.Id}", p.OccurredAt, category, p.Event == "SIM_SIGNAL" ? "Simulator" : "PLC", direction, p.Event, $"{p.StationId}: {p.Message}", p.DiagCode,
                p.Level.ToString() == "Info" ? "info" : "warning", at.LegId, null, at.TransactionId, tagged is { Length: > 0 } ? "exact" : "station-time"));
        }
        // real-mode write decisions are audited per station (CR-044)
        foreach (var a in await db.AuditLog.AsNoTracking().Where(a => a.Action.StartsWith("PLC_WRITE") && a.OccurredAt >= start && a.OccurredAt <= end).OrderByDescending(a => a.OccurredAt).Take(PerSource).ToListAsync(ct))
        {
            var text = $"{a.TargetId} {a.Detail} {a.AfterJson}";
            if (scope.Stations.FirstOrDefault(s => a.OccurredAt >= s.From && a.OccurredAt <= s.To && (text.Contains($"\"{s.Code}\"", StringComparison.Ordinal) || text.Contains($"{s.Code}/", StringComparison.Ordinal))) is not { } at) continue;
            events.Add(new($"audit:{a.Id}", a.OccurredAt, "PlcWrite", "WCS", "WcsToPlc", a.Action, a.Detail ?? at.Code, a.Result.ToString(), a.Result.ToString() == "Success" ? "info" : "warning", at.LegId, null, at.TransactionId, "station-time"));
        }
        var plcs = scope.Stations.Where(s => s.PlcId != null).Select(s => s.PlcId!).Distinct().ToList();
        foreach (var f in await db.PlcExchangeLog.AsNoTracking().Where(f => plcs.Contains(f.PlcId) && f.OccurredAt >= start && f.OccurredAt <= end && f.Operation.Contains("Write")).OrderByDescending(f => f.OccurredAt).Take(200).ToListAsync(ct))
            events.Add(new($"frame:{f.Id}", f.OccurredAt, "PlcWrite", "PLC", "WcsToPlc", $"{f.Operation} {f.Device}{f.StartAddress}", $"{f.PlcId}: {f.Points} point(s), {f.DurationMs} ms" + (f.Error is null ? "" : $". {f.Error}"), f.Outcome, f.Error is null ? "info" : "error", null, null, null, "station-time"));
    }

    // ================================================================================ detail
    public async Task<TraceDetail?> DetailAsync(string eventId, CancellationToken ct)
    {
        var parts = eventId.Split(':', 2);
        if (parts.Length != 2 || !Guid.TryParse(parts[1], out var id)) return null;
        var f = new Dictionary<string, string?>(); var blocks = new List<TraceBlock>();
        void Block(string label, string? text) { if (!string.IsNullOrWhiteSpace(text)) blocks.Add(new(label, Pretty(text))); }
        string At(DateTimeOffset d) => d.ToString("O");
        switch (parts[0])
        {
            case "rcs":
                if (await db.RcsMessages.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct) is not { } m) return null;
                f = new() { ["time"] = At(m.CreatedAt), ["type"] = m.MessageType, ["protocol"] = m.Protocol, ["endpoint"] = m.Endpoint, ["method"] = m.HttpMethod, ["httpStatus"] = m.HttpStatusCode?.ToString(), ["result"] = m.Result, ["errorCode"] = m.ErrorCode, ["error"] = m.ErrorMessage, ["taskCode"] = m.RequestCode, ["rcsTaskId"] = m.RcsTaskCode, ["durationMs"] = m.DurationMs?.ToString(), ["correlationId"] = m.CorrelationId, ["truncated"] = m.PayloadTruncated ? "true" : null };
                Block(m.Direction == RcsMessageDirection.Out ? "request" : "response", m.Payload);
                break;
            case "callback":
                if (await db.RcsCallbackLog.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct) is not { } c) return null;
                f = new() { ["receivedAt"] = At(c.ReceivedAt), ["processedAt"] = c.ProcessedAt?.ToString("O"), ["endpoint"] = c.Path, ["method"] = "POST", ["source"] = c.SourceAddress, ["httpStatus"] = c.HttpStatus?.ToString(), ["callbackMethod"] = c.Method, ["taskCode"] = c.TaskCode, ["robotCode"] = c.RobotCode, ["reqCode"] = c.ReqCode, ["currentPositionCode"] = c.PositionCode,
                    ["sessionId"] = c.SessionId?.ToString(), ["state"] = c.State.ToString(), ["changedBusiness"] = c.State == RcsCallbackState.Applied ? "true" : "false", ["repeats"] = c.DuplicateCount.ToString(), ["note"] = c.ErrorMessage };
                Block("rawBody", c.RequestJson); Block("wcsResponse", c.ResponseJson);
                break;
            case "continue":
                if (await db.RcsContinueRequests.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct) is not { } r) return null;
                f = new() { ["createdAt"] = At(r.CreatedAt), ["sentAt"] = r.SentAt?.ToString("O"), ["trigger"] = r.TriggerKey, ["destination"] = r.DestinationCode, ["taskCode"] = r.RequestCode, ["rcsTaskId"] = r.RcsTaskId, ["reqCode"] = r.ReqCode, ["state"] = r.State.ToString(), ["attempts"] = r.Attempts.ToString(), ["blocked"] = r.BlockReason, ["httpStatus"] = r.HttpStatus?.ToString(), ["rcsCode"] = r.ResponseCode, ["rcsMessage"] = r.ResponseMessage, ["decidedBy"] = r.ResolvedBy, ["decision"] = r.ResolutionNote, ["sessionId"] = r.SessionId.ToString() };
                foreach (var x in await db.RcsMessages.AsNoTracking().Where(x => x.RequestCode == r.RequestCode && x.MessageType.StartsWith("Continue Task")).OrderBy(x => x.Seq).ToListAsync(ct))
                    Block($"{x.MessageType} {x.CreatedAt:O} {x.Result}", x.Payload ?? x.ErrorMessage);
                break;
            case "session":
                if (await db.RcsTaskSessions.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct) is not { } s) return null;
                f = new() { ["sessionId"] = s.Id.ToString(), ["owner"] = $"{s.OwnerKind} {s.OwnerId}", ["wcsTaskCode"] = s.RequestCode, ["createReqCode"] = s.CreateReqCode, ["rcsTaskId"] = s.RcsTaskId, ["taskIdSource"] = s.TaskIdSource.ToString(), ["taskTyp"] = s.TaskTyp, ["agvCode"] = s.AgvCode, ["state"] = s.State.ToString(), ["lastRcsStatus"] = s.LastRcsStatus, ["note"] = s.Note, ["closedBy"] = s.ClosedBy };
                break;
            case "change":
                if (await db.DataChanges.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct) is not { } d) return null;
                f = new() { ["time"] = At(d.OccurredAt), ["entity"] = d.EntityType, ["entityId"] = d.EntityId.ToString(), ["ownerId"] = d.OwnerId?.ToString(), ["change"] = d.ChangeType, ["source"] = d.Source, ["actor"] = d.Actor, ["reason"] = d.Reason, ["correlationId"] = d.CorrelationId };
                Block("beforeAfter", d.ChangesJson);
                break;
            case "plc":
                if (await db.PlcCommLog.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct) is not { } p) return null;
                f = new() { ["time"] = At(p.OccurredAt), ["plc"] = p.PlcId, ["station"] = p.StationId, ["event"] = p.Event, ["level"] = p.Level.ToString(), ["code"] = p.DiagCode, ["stage"] = p.Stage };
                Block("message", p.Message); Block("data", p.DetailsJson);
                break;
            case "frame":
                if (await db.PlcExchangeLog.AsNoTracking().FirstOrDefaultAsync(e => e.Id == id, ct) is not { } fr) return null;
                f = new() { ["time"] = At(fr.OccurredAt), ["plc"] = fr.PlcId, ["operation"] = fr.Operation, ["command"] = fr.Command, ["address"] = $"{fr.Device}{fr.StartAddress}", ["points"] = fr.Points.ToString(), ["endCode"] = fr.EndCode?.ToString(), ["outcome"] = fr.Outcome, ["error"] = fr.Error, ["durationMs"] = fr.DurationMs.ToString() };
                Block("requestHex", fr.RequestHex); Block("responseHex", fr.ResponseHex);
                break;
            case "audit":
                if (await db.AuditLog.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct) is not { } a) return null;
                f = new() { ["time"] = At(a.OccurredAt), ["action"] = a.Action, ["actor"] = a.Actor, ["role"] = a.ActorRole, ["target"] = $"{a.TargetType} {a.TargetId}", ["result"] = a.Result.ToString(), ["detail"] = a.Detail };
                Block("before", a.BeforeJson); Block("after", a.AfterJson);
                break;
            case "log":
                if (await db.SystemLog.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct) is not { } l) return null;
                f = new() { ["time"] = At(l.OccurredAt), ["level"] = l.Level, ["source"] = l.Source, ["eventCode"] = l.EventCode, ["correlationId"] = l.CorrelationId };
                Block("message", l.Message); Block("error", l.Exception); Block("data", l.DetailsJson);
                break;
            case "task":
                if (await db.TaskHistory.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct) is not { } h) return null;
                f = new() { ["time"] = At(h.OccurredAt), ["event"] = h.EventName, ["source"] = h.Source, ["from"] = h.FromState?.ToString(), ["to"] = h.ToState?.ToString(), ["taskId"] = h.TaskId.ToString(), ["code"] = h.DetailCode };
                Block("detail", h.Detail); Block("data", h.DetailArgsJson);
                break;
            case "route":
                if (await db.RoutingEvents.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct) is not { } e) return null;
                f = new() { ["time"] = At(e.OccurredAt), ["event"] = e.Kind, ["source"] = e.Source, ["orderId"] = e.OrderId.ToString(), ["legId"] = e.LegId?.ToString(), ["stationTransactionId"] = e.TransactionId?.ToString() };
                Block("detail", e.Detail);
                break;
            case "ledger":
                if (await db.InventoryTransactions.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct) is not { } i) return null;
                f = new() { ["time"] = At(i.OccurredAt), ["event"] = i.EventType.ToString(), ["rackId"] = i.RackId?.ToString(), ["before"] = i.StatusBefore?.ToString(), ["after"] = i.StatusAfter?.ToString(), ["from"] = i.FromLocationId?.ToString(), ["to"] = i.ToLocationId?.ToString(), ["source"] = i.Source.ToString(), ["actor"] = i.UserName, ["note"] = i.Note };
                break;
            case "station":
                if (await db.StationTransactions.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct) is not { } t) return null;
                f = new() { ["transactionId"] = t.Id.ToString(), ["plc"] = t.PlcId, ["station"] = t.LocationCode, ["operation"] = t.Operation.ToString(), ["state"] = t.State.ToString(), ["handshakeStep"] = t.HandshakeStep.ToString(), ["requestId"] = t.RequestId, ["simulated"] = t.Simulated ? "true" : "false" };
                break;
            default: return null;
        }
        return new TraceDetail(eventId, f.Where(x => !string.IsNullOrEmpty(x.Value)).ToDictionary(x => x.Key, x => x.Value), blocks);
    }

    // ================================================================================ search
    public async Task<IReadOnlyList<TraceHit>> SearchAsync(string text, CancellationToken ct)
    {
        var q = (text ?? "").Trim();
        if (q.Length < 3) return [];
        var hits = new List<TraceHit>();
        async Task Task_(Guid id, string by) { if (await db.Tasks.AsNoTracking().Where(t => t.Id == id).Select(t => new { t.RequestKey, t.CreatedAt }).FirstOrDefaultAsync(ct) is { } t) hits.Add(new("Task", id, t.RequestKey, by, null, t.CreatedAt)); }
        async Task Order_(Guid id, string by) { if (await db.TransportOrders.AsNoTracking().Where(o => o.Id == id).Select(o => new { o.RequestKey, o.ProcessCode, o.CreatedAt }).FirstOrDefaultAsync(ct) is { } o) hits.Add(new("Order", id, $"{o.ProcessCode} {o.RequestKey}", by, null, o.CreatedAt)); }
        async Task Owner_(Guid id, string by)
        {
            await Task_(id, by); await Order_(id, by);
            if (await db.TransportLegs.AsNoTracking().Where(l => l.Id == id).Select(l => (Guid?)l.OrderId).FirstOrDefaultAsync(ct) is { } order) await Order_(order, by);
        }
        if (Guid.TryParse(q, out var guid))
        {
            await Owner_(guid, "id");
            if (await db.RcsTaskSessions.AsNoTracking().Where(s => s.Id == guid).Select(s => s.OwnerId).FirstOrDefaultAsync(ct) is { } s) await Owner_(s, "sessionId");
            if (await db.StationTransactions.AsNoTracking().Where(s => s.Id == guid).Select(s => s.OrderId).FirstOrDefaultAsync(ct) is { } o) await Order_(o, "stationTransaction");
        }
        foreach (var id in await db.Tasks.AsNoTracking().Where(t => t.RequestKey == q || t.RcsRequestCode == q || t.RcsTaskCode == q || t.RobotCode == q).OrderByDescending(t => t.CreatedAt).Select(t => t.Id).Take(50).ToListAsync(ct)) await Task_(id, "task");
        foreach (var id in await db.TransportOrders.AsNoTracking().Where(o => o.RequestKey == q).Select(o => o.Id).Take(20).ToListAsync(ct)) await Order_(id, "requestKey");
        foreach (var id in await db.TransportLegs.AsNoTracking().Where(l => l.AgvRequestCode == q || l.AgvTaskCode == q || l.RobotCode == q).OrderByDescending(l => l.CreatedAt).Select(l => l.OrderId).Take(50).ToListAsync(ct)) await Order_(id, "leg");
        var continueSessions = await db.RcsContinueRequests.AsNoTracking().Where(c => c.ReqCode == q).Select(c => c.SessionId).ToListAsync(ct);
        foreach (var owner in await db.RcsTaskSessions.AsNoTracking().Where(s => s.RcsTaskId == q || s.RequestCode == q || s.CreateReqCode == q || continueSessions.Contains(s.Id)).Select(s => s.OwnerId).Take(50).ToListAsync(ct))
            if (owner is { } id) await Owner_(id, "rcsSession");
        foreach (var c in await db.RcsCallbackLog.AsNoTracking().Where(c => c.ReqCode == q || c.TaskCode == q || c.RobotCode == q).OrderByDescending(c => c.ReceivedAt).Take(100).ToListAsync(ct))
        {
            var owner = c.SessionId is { } sid ? await db.RcsTaskSessions.AsNoTracking().Where(s => s.Id == sid).Select(s => s.OwnerId).FirstOrDefaultAsync(ct) : null;
            if (owner is { } id) { if (c.RobotCode != q) await Owner_(id, "callback"); }
            else hits.Add(new("Callback", null, $"{c.Method} {c.TaskCode} ({c.State})", "callback", $"callback:{c.Id}", c.ReceivedAt));
        }
        foreach (var m in await db.RcsMessages.AsNoTracking().Where(m => m.RcsTaskCode == q || m.RequestCode == q).OrderByDescending(m => m.CreatedAt).Take(50).ToListAsync(ct))
            if (m.TaskId is { } id) await Owner_(id, "rcsMessage"); else hits.Add(new("Message", null, $"{m.MessageType} {m.Result}", "rcsMessage", $"rcs:{m.Id}", m.CreatedAt));
        return hits.GroupBy(h => (h.OwnerType, Key: h.OwnerId?.ToString() ?? h.EventId)).Select(g => g.First()).OrderByDescending(h => h.At).Take(100).ToList();
    }

    // ================================================================================ wording
    private static string CategoryOf(string kind) =>
        kind.Contains("RECONCILIATION", StringComparison.Ordinal) || kind.Contains("REJECTED", StringComparison.Ordinal) || kind.Contains("INTERRUPTED", StringComparison.Ordinal) || kind.Contains("_ERROR", StringComparison.Ordinal) ? "Problem"
        : kind.Contains("CONTINUE", StringComparison.Ordinal) || kind.Contains("DESTINATION", StringComparison.Ordinal) ? "Trigger"
        : kind.StartsWith("PLC_", StringComparison.Ordinal) ? "PlcSignal" : "Wcs";

    private static string LevelOf(string kind) =>
        kind.Contains("RECONCILIATION", StringComparison.Ordinal) || kind.Contains("FAILED", StringComparison.Ordinal) ? "error"
        : kind.Contains("REJECTED", StringComparison.Ordinal) || kind.Contains("UNKNOWN", StringComparison.Ordinal) || kind.Contains("IGNORED", StringComparison.Ordinal) || kind.Contains("INTERRUPTED", StringComparison.Ordinal) || kind.Contains("ERROR", StringComparison.Ordinal) || kind.Contains("WAITING", StringComparison.Ordinal) ? "warning" : "info";

    private static string? Arg(string? details, string name)
    {
        if (string.IsNullOrEmpty(details)) return null;
        try
        {
            using var doc = JsonDocument.Parse(details);
            return doc.RootElement.TryGetProperty("args", out var a) && a.TryGetProperty(name, out var v) ? v.ToString() : null;
        }
        catch (JsonException) { return null; }
    }

    private static string Describe(string changesJson)
    {
        using var doc = JsonDocument.Parse(changesJson);
        var text = new StringBuilder();
        foreach (var c in doc.RootElement.EnumerateArray().OrderByDescending(c => c.GetProperty("field").GetString() is "State" or "Status").Take(4))
            text.Append(text.Length == 0 ? "" : "; ").Append(c.GetProperty("field").GetString()).Append(": ").Append(Short(c.GetProperty("before"))).Append(" -> ").Append(Short(c.GetProperty("after")));
        var more = doc.RootElement.GetArrayLength() - 4;
        if (more > 0) text.Append($" (+{more})");
        return text.ToString();
        static string Short(JsonElement e) => e.ValueKind == JsonValueKind.Null ? "∅" : e.GetString() is { Length: > 40 } s ? s[..40] + "…" : e.GetString() ?? "";
    }

    private static string Pretty(string text)
    {
        try
        {
            using var doc = JsonDocument.Parse(text);
            return JsonSerializer.Serialize(doc.RootElement, new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        }
        catch (JsonException) { return text; }
    }
}
