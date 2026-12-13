using WCS.Application.RcsAgvs;

namespace WCS.Api.Api;

/// <summary>CR-158: the AGV table (robot code, number sent to the PLC, display name). Every signed-in user reads it; an Admin changes it.</summary>
public static class RcsAgvEndpoints
{
    public static void MapRcsAgvApi(this RouteGroupBuilder api, string adminPolicy)
    {
        api.MapGet("/rcs-agvs", async (HttpContext c, RcsAgvService s, CancellationToken ct) => ApiResults.Ok(c, await s.ListAsync(ct))).WithTags("RCS AGV");
        var cfg = api.MapGroup("/config/rcs-agvs").WithTags("RCS AGV").RequireAuthorization(adminPolicy);
        cfg.MapPost("", async (HttpContext c, RcsAgvInput r, RcsAgvService s, CancellationToken ct) =>
            ApiResults.Ok(c, await Audited.RunAsync(c, "CONFIG_RCS_AGV_ADD", "RcsAgv", r.RobotCode, null,
                () => s.AddAsync(r, c.Actor().Username, ct), x => new { x.RobotCode, x.Number, x.DisplayName })));
        cfg.MapPut("{id:guid}", async (HttpContext c, Guid id, RcsAgvInput r, RcsAgvService s, CancellationToken ct) =>
            ApiResults.Ok(c, await Audited.RunAsync(c, "CONFIG_RCS_AGV_UPDATE", "RcsAgv", id.ToString(), null,
                () => s.UpdateAsync(id, r, c.Actor().Username, ct), x => new { x.RobotCode, x.Number, x.DisplayName })));
        cfg.MapDelete("{id:guid}", async (HttpContext c, Guid id, RcsAgvService s, CancellationToken ct) =>
            ApiResults.Ok(c, await Audited.RunAsync(c, "CONFIG_RCS_AGV_DELETE", "RcsAgv", id.ToString(), null,
                async () => { await s.DeleteAsync(id, ct); return new { id }; }, x => x)));
    }
}
