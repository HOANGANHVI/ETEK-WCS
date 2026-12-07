using WCS.Application.Startup;

namespace WCS.Api.Api;

public sealed record StartupResetRequest(string? Confirm);

/// <summary>CR-141: "keep or start fresh" at start-up. Admin only; nothing is written to a PLC; the reset needs the typed confirmation and is audited.</summary>
internal static class StartupResetEndpoints
{
    public static void MapStartupReset(this RouteGroupBuilder api)
    {
        var g = api.MapGroup("/system/startup").WithTags("System").RequireAuthorization(AuthSetup.AdminPolicy);
        g.MapGet("", async (HttpContext c, StartupResetService s, CancellationToken ct) => ApiResults.Ok(c, await s.StateAsync(ct)));
        g.MapPost("reset", async (HttpContext c, StartupResetRequest r, StartupResetService s, CancellationToken ct) =>
            ApiResults.Ok(c, await Audited.RunAsync(c, "STARTUP_RESET", "System", null, null,
                () => s.ResetAsync(c.Actor().Username, r.Confirm, ct), x => new { before = x.Before, after = x.After, x.OrdersCancelled, notes = x.Notes.Count })));
    }
}
