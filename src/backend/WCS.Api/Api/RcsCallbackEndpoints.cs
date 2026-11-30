using System.Text;
using System.Text.Json;
using WCS.Application.Abstractions;
using WCS.Application.RealDispatch;
using WCS.Domain.Rcs;

namespace WCS.Api.Api;

/// <summary>
/// CR-030: the RCS -> WCS callback endpoint (agvCallback, RCS-2000 API V3.3 5.3.1). It is outside the browser API (no cookie, no client header). CR-084: no authentication and no on / off switch -
/// every call on the configured path and on its aliases is received and answered <c>{"code":"0","message":"Done","reqCode":""}</c> once it is saved. The size limit stays; secrets are masked in logs.
/// </summary>
internal static class RcsCallbackEndpoints
{
    public static void MapRcsCallback(this WebApplication app)
    {
        foreach (var path in CallbackPaths.Of(app.Configuration))
        {
            if (!CallbackPaths.Usable(path))
            {
                app.Logger.LogError("Rcs:RealDispatch:Callback path '{Path}' is not usable (it must start with '/' and must not be under /api or /hubs): it is NOT mapped. {EventCode}", path, "RCS_CALLBACK_PATH_INVALID");
                continue;
            }
            Map(app, path);
        }
    }

    private static void Map(WebApplication app, string path)
    {
        app.MapPost(path, async (HttpContext c, RcsCallbackService svc, CancellationToken ct) =>
        {
            if (c.Request.ContentLength is { } len && len > svc.MaxBodyBytes) return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
            using var ms = new MemoryStream();
            var buf = new byte[8192]; int n;
            while ((n = await c.Request.Body.ReadAsync(buf, ct)) > 0)
            {
                if (ms.Length + n > svc.MaxBodyBytes) return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
                ms.Write(buf, 0, n);
            }
            var body = Encoding.UTF8.GetString(ms.ToArray());
            var r = await svc.HandleAsync(body, ct, c.Connection.RemoteIpAddress?.ToString());
            // CR-038: the service records the callback (linked to its task, secrets masked)
            return Results.Json(RcsCallbackAnswer.For(r), new JsonSerializerOptions(JsonSerializerDefaults.Web));
        }).AllowAnonymous().WithTags("RcsCallback");
    }
}
