using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using WCS.Application.Abstractions;
using WCS.Application.Plc;
using WCS.Application.Services;
using WCS.Infrastructure.Seeding;

namespace WCS.Runtime;

/// <summary>Background loop: station request intake, then one PER_AGV scheduler pass. Errors never stop the loop.</summary>
public sealed class SchedulerHostedService(IServiceScopeFactory scopes, IOptions<SchedulerOptions> options, ILogger<SchedulerHostedService> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var origin = WCS.Application.Abstractions.TraceOrigin.Begin(WCS.Application.Abstractions.TraceOrigin.Worker);   // CR-080
        var interval = TimeSpan.FromMilliseconds(Math.Max(100, options.Value.TickIntervalMs));
        using var timer = new PeriodicTimer(interval);
        do
        {
            // CR-008A (AUDIT-002): two independent exception scopes. A failing station intake must never stop the scheduler pass that dispatches / recovers tasks.
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<StationRequestProcessor>().RunOnceAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Station request intake failed (the scheduler pass still runs)");
            }
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<ITaskScheduler>().RunOnceAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Scheduler tick failed");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}

public sealed class AgvStatusHostedService(IServiceScopeFactory scopes, Microsoft.Extensions.Options.IOptions<WCS.Application.Fleet.RcsFleetOptions> fleetOptions, ILogger<AgvStatusHostedService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // CR-027: ONE loop. Its tick is the fleet interval (default 5 s); the existing per-AGV refresh keeps its own 10 s cadence (every n-th tick), the fleet query runs every tick
        // (FleetService applies the configured interval itself). No second polling service exists.
        var tick = Math.Max(1, fleetOptions.Value.IntervalSeconds);
        var agvEvery = Math.Max(1, (int)Math.Ceiling(10.0 / tick));
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(tick));
        for (long n = 0; ; n++)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                if (n % agvEvery == 0) await scope.ServiceProvider.GetRequiredService<AgvStatusService>().RefreshAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "AGV status refresh failed");
            }
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<WCS.Application.Fleet.FleetService>().RefreshAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "RCS fleet refresh failed");
            }
            if (!await timer.WaitForNextTickAsync(stoppingToken)) break;
        }
    }
}

/// <summary>
/// Starts the 4 PLC workers once the IO catalog exists in the database (the seed hosted service creates it), and stops them with the host.
/// Disabled by Plc:RuntimeEnabled=false. A database that is not migrated yet only delays the start (it never crashes the host).
/// </summary>
public sealed class PlcRuntimeHostedService(IPlcRuntime runtime, IServiceScopeFactory scopes, WCS.Application.RuntimeSettings.RuntimeSettingsService settings, ILogger<PlcRuntimeHostedService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var any = (await scope.ServiceProvider.GetRequiredService<WCS.Application.Plc.IPlcConfigRepository>().ListConnectionsAsync(stoppingToken)).Count > 0;
                if (any)
                {
                    await settings.EnsureLoadedAsync(stoppingToken);   // CR-081: the PLC switches an Admin saved
                    await runtime.StartAsync(stoppingToken);
                    break;
                }
                logger.LogInformation("PLC runtime is waiting for the PLC catalog to be seeded");
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogWarning(ex, "PLC runtime could not start yet (is the database migrated?)"); }
            await Task.Delay(TimeSpan.FromSeconds(3), stoppingToken);
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken);
        await runtime.StopAsync();
    }
}

/// <summary>Ticks the handshake coordinator (observation always; writes only for approved rules).</summary>
public sealed class HandshakeHostedService(HandshakeCoordinator coordinator, ILogger<HandshakeHostedService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(250));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try { await coordinator.StepAsync(stoppingToken); }
            catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogError(ex, "Handshake step failed"); }
        }
    }
}

/// <summary>Runs the additive seed at host start (not during design-time tooling, which never starts the host).</summary>
public sealed class DatabaseSeedHostedService(IServiceScopeFactory scopes, ILogger<DatabaseSeedHostedService> logger) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<WcsDataSeeder>().SeedAsync(cancellationToken);
            await scope.ServiceProvider.GetRequiredService<WCS.Application.Abstractions.IExecutionModeService>().InitializeAsync(cancellationToken);   // CR-038: load (or create) the mode; unresolved Real dispatches -> RECOVERY_REQUIRED
            await scope.ServiceProvider.GetRequiredService<WCS.Infrastructure.Plc.PlcCatalogSeeder>().SeedAsync(cancellationToken);
            await scope.ServiceProvider.GetRequiredService<DefaultProcessSeeder>().SeedAsync(cancellationToken);   // CR-039: after the locations and the PLC ports
            await scope.ServiceProvider.GetRequiredService<WCS.Infrastructure.Auth.AdminBootstrapper>().RunAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Seeding failed. Has the database migration been applied (dotnet ef database update)?");
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

/// <summary>CR-142: compares the stock of every Buffer with its rack sensor. Read only; an error never stops the loop.</summary>
public sealed class BufferSensorHostedService(IServiceScopeFactory scopes, IOptions<BufferSensorOptions> options, ILogger<BufferSensorHostedService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(Math.Max(1, options.Value.EvaluateSeconds)));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<BufferSensorService>().EvaluateAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Buffer sensor comparison failed");
            }
        }
    }
}
