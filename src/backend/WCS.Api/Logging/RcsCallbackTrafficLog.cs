using System.Diagnostics;
using System.Text;
using WCS.Application.Logging;

namespace WCS.Api.Logging;

/// <summary>
/// CR-082: one system log line for EVERY HTTP call that reaches the RCS callback path (or anything under /rcs): who called, what path, what WCS answered. A call that was not answered with 200 (switched off,
/// not authenticated, wrong path) also keeps the beginning of its body, masked: without it a refused callback would leave nothing to analyse. Never changes the answer.
/// </summary>
public static class RcsCallbackTrafficLog
{
    private const int KeepBody = 1500, ReadBody = 65536;

    public static void UseRcsCallbackTrafficLog(this WebApplication app, string callbackPath) => app.Use(async (context, next) =>
    {
        var request = context.Request;
        if (!request.Path.StartsWithSegments("/rcs") && !request.Path.Equals(callbackPath, StringComparison.OrdinalIgnoreCase)) { await next(); return; }
        request.EnableBuffering();
        var watch = Stopwatch.StartNew();
        try { await next(); }
        finally
        {
            try
            {
                var status = context.Response.StatusCode;
                string? body = null;
                if (status != StatusCodes.Status200OK && request.Body.CanSeek)
                {
                    request.Body.Position = 0;
                    var buffer = new byte[ReadBody]; var read = 0; int n;
                    while (read < ReadBody && (n = await request.Body.ReadAsync(buffer.AsMemory(read, ReadBody - read))) > 0) read += n;
                    // masked as JSON (token, password, secret fields) BEFORE it is cut, then once more as free text
                    var masked = WCS.Infrastructure.ModeControl.RcsPayloadMasker.MaskText(Encoding.UTF8.GetString(buffer, 0, read));
                    body = LogSanitizer.Redact(masked, KeepBody);
                }
                var log = context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("WCS.Rcs.CallbackTraffic");
                log.Log(status == StatusCodes.Status200OK ? LogLevel.Information : LogLevel.Warning,
                    "RCS callback HTTP {Verb} {CallPath} from {Remote} -> {StatusCode} in {Elapsed} ms; length {Length}; content type {ContentType}; body {Body}. {EventCode}",
                    request.Method, request.Path.Value, context.Connection.RemoteIpAddress?.ToString(), status, watch.ElapsedMilliseconds, request.ContentLength, request.ContentType, body ?? "-", "RCS_CALLBACK_HTTP");
            }
            catch (Exception) { /* diagnostics must never disturb the callback */ }
        }
    });
}
