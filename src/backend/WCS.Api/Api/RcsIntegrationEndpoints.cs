using WCS.Application.RcsIntegration;

namespace WCS.Api.Api;

public sealed record RcsDecisionBody(string? Reason);

/// <summary>
/// CR-080: what the RCS integration could not decide by itself, and the Admin's decisions on it. Admin only, audited. Reading sends nothing. "resend" queues the SAME continueTask request
/// (same reqCode) to be sent once; "confirm" and "close" send nothing.
/// </summary>
public static class RcsIntegrationEndpoints
{
    public static void MapRcsIntegrationApi(this WebApplication app)
    {
        var g = app.MapGroup("/api/rcs-integration").WithTags("RcsIntegration").RequireAuthorization(AuthSetup.AdminPolicy);

        g.MapGet("attention", async (HttpContext c, RcsIntegrationService s, CancellationToken ct) => ApiResults.Ok(c, await s.AttentionAsync(ct)));
        g.MapPost("continue/{id:guid}/resend", async (HttpContext c, Guid id, RcsDecisionBody b, RcsIntegrationService s, CancellationToken ct) =>
            ApiResults.Ok(c, await Audited.RunAsync(c, "RCS_CONTINUE_RESEND", "RcsContinueRequest", id.ToString(), null, () => s.ResendContinueAsync(id, b.Reason, c.Actor().Username, ct), x => new { state = x }, b.Reason)));
        g.MapPost("continue/{id:guid}/confirm", async (HttpContext c, Guid id, RcsDecisionBody b, RcsIntegrationService s, CancellationToken ct) =>
            ApiResults.Ok(c, await Audited.RunAsync(c, "RCS_CONTINUE_CONFIRM", "RcsContinueRequest", id.ToString(), null, () => s.ConfirmContinueAsync(id, b.Reason, c.Actor().Username, ct), x => new { state = x }, b.Reason)));
        g.MapPost("sessions/{id:guid}/close", async (HttpContext c, Guid id, RcsDecisionBody b, RcsIntegrationService s, CancellationToken ct) =>
            ApiResults.Ok(c, await Audited.RunAsync(c, "RCS_SESSION_CLOSE", "RcsTaskSession", id.ToString(), null, () => s.CloseSessionAsync(id, b.Reason, c.Actor().Username, ct), x => new { state = x }, b.Reason)));
    }
}
