using Microsoft.Extensions.Options;
using WCS.Application.Abstractions;
using WCS.Application.Common;
using WCS.Application.Plc;
using WCS.Domain.Plc;

namespace WCS.Api.Api;

public sealed record BufferSensorRequest(string? PlcId, string? Address, bool Enabled);
public sealed record BufferResolveRequest(string? Note);
public sealed record BufferSimulateRequest(string PlcId, bool Occupied);

/// <summary>
/// CR-142: the rack sensor bit of the Buffers P1..P4. Reading is open to every signed-in user (the PLC and the address are shown to an Admin only); choosing the PLC and the bit,
/// and closing a request to reconcile, are Admin actions and are audited. Nothing here writes a PLC or changes the stock.
/// </summary>
internal static class BufferSensorEndpoints
{
    private static bool IsAdmin(HttpContext c) => c.User.IsInRole(nameof(WCS.Domain.Users.UserRole.Admin));

    public static void MapBufferSensors(this RouteGroupBuilder api)
    {
        var g = api.MapGroup("/buffers").WithTags("Buffers");
        g.MapGet("sensors", async (HttpContext c, BufferSensorService s, CancellationToken ct) =>
        {
            var list = await s.ListAsync(ct);
            return ApiResults.Ok(c, IsAdmin(c) ? list : list.Select(v => v with { PlcId = null, Address = null, DefaultAddress = "" }).ToList());
        }).RequireAuthorization();
        g.MapGet("mismatches", async (HttpContext c, BufferSensorService s, int? take, CancellationToken ct) => ApiResults.Ok(c, await s.MismatchesAsync(take ?? 100, ct))).RequireAuthorization();
        g.MapPut("sensors/{code}", async (HttpContext c, string code, BufferSensorRequest r, BufferSensorService s, CancellationToken ct) =>
            ApiResults.Ok(c, await Audited.RunAsync(c, "BUFFER_SENSOR_CONFIG", "Buffer", code, null,
                () => s.ConfigureAsync(code, new BufferSensorUpdate(r.PlcId, r.Address, r.Enabled), c.Actor().Username, ct), x => new { x.PlcId, x.Address, x.Enabled })))
            .RequireAuthorization(AuthSetup.AdminPolicy);
        g.MapPost("mismatches/{id:guid}/resolve", async (HttpContext c, Guid id, BufferResolveRequest r, BufferSensorService s, CancellationToken ct) =>
            ApiResults.Ok(c, await Audited.RunAsync(c, "BUFFER_MISMATCH_RESOLVE", "BufferMismatch", id.ToString(), null,
                () => s.ResolveAsync(id, c.Actor().Username, r.Note, ct), x => new { x.LocationCode, x.Status, r.Note })))
            .RequireAuthorization(AuthSetup.AdminPolicy);
        // simulator only (never in Production): acts as "the PLC side" of the sensor bit of a Buffer
        g.MapPost("sensors/{code}/simulate", async (HttpContext c, string code, BufferSimulateRequest r, ISimulatorControl ctl, IOptions<PlcRuntimeOptions> o, IWebHostEnvironment env) =>
        {
            if (env.IsProduction()) throw AppException.Conflict("NOT_AVAILABLE_IN_PRODUCTION", "Chức năng kỹ thuật này không khả dụng trong môi trường vận hành.");
            if (o.Value.Mode != PlcRuntimeMode.Simulator) throw AppException.Conflict("NOT_SIMULATOR_MODE", "Chỉ dùng được ở chế độ SIMULATOR.");
            ctl.SetValue(r.PlcId, "BUFFER", "BufferSensor-" + code, PointValue.OfBool(r.Occupied));
            await Audited.WriteAsync(c, "BUFFER_SENSOR_SIMULATE", "Buffer", code, $"{r.PlcId}: {(r.Occupied ? "rack" : "no rack")}");
            return ApiResults.Ok(c, new { code, r.PlcId, r.Occupied });
        }).RequireAuthorization(AuthSetup.AdminPolicy);
    }
}
