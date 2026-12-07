using WCS.Application.Plc;
using WCS.Application.RuntimeSettings;

namespace WCS.Api.Api;

public sealed record SaveRealRcsRequest(RealRcsSettings Settings, string Reason);
public sealed record SaveNetworkRequest(NetworkSettings Settings, string Reason);
public sealed record SavePlcSwitchRequest(PlcSwitchSettings Settings, bool ConfirmRealPlc, string Reason);
public sealed record SaveDispatchRequest(DispatchSettings Settings, string Reason);   // CR-143

/// <summary>CR-081 (Admin only): the switches that used to be set in the deployment .env file. Saving changes the configuration only; nothing is sent to the RCS or written to a PLC.</summary>
internal static class RuntimeSettingsEndpoints
{
    public static void MapRuntimeSettingsApi(this WebApplication app)
    {
        var g = app.MapGroup("/api/runtime-settings").WithTags("RuntimeSettings").RequireAuthorization(AuthSetup.AdminPolicy);
        g.MapGet("", async (HttpContext c, RuntimeSettingsService s, CancellationToken ct) => ApiResults.Ok(c, await s.GetAsync(ct)));
        g.MapPut("real-rcs", async (HttpContext c, SaveRealRcsRequest r, RuntimeSettingsService s, CancellationToken ct) =>
        {
            await s.SaveRealRcsAsync(r.Settings, r.Reason, c.Actor().Username, ct);
            return ApiResults.Ok(c, await s.GetAsync(ct));
        });
        g.MapPut("network", async (HttpContext c, SaveNetworkRequest r, RuntimeSettingsService s, CancellationToken ct) =>
        {
            await s.SaveNetworkAsync(r.Settings, r.Reason, c.Actor().Username, ct);
            return ApiResults.Ok(c, await s.GetAsync(ct));
        });
        g.MapPut("dispatch", async (HttpContext c, SaveDispatchRequest r, RuntimeSettingsService s, CancellationToken ct) =>   // CR-143
        {
            await s.SaveDispatchAsync(r.Settings, r.Reason, c.Actor().Username, ct);
            return ApiResults.Ok(c, await s.GetAsync(ct));
        });
        g.MapPut("plc", async (HttpContext c, SavePlcSwitchRequest r, RuntimeSettingsService s, IPlcRuntime runtime, IWebHostEnvironment env, CancellationToken ct) =>
        {
            await s.SavePlcAsync(r.Settings, r.ConfirmRealPlc, env.IsProduction(), r.Reason, c.Actor().Username, ct);
            if (runtime.Running)
            {   // the workers are built for one mode: they are stopped (connections closed) and built again from the saved switches
                await runtime.StopAsync();
                await runtime.StartAsync(CancellationToken.None);
            }
            return ApiResults.Ok(c, await s.GetAsync(ct));
        });
    }
}
