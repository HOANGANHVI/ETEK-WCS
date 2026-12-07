using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace WCS.Runtime;

public static class DependencyInjection
{
    /// <summary>Registers background workers. Set Runtime:EnableWorkers=false to run the API without the scheduler.</summary>
    public static IServiceCollection AddWcsRuntime(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddHostedService<ApplicationLifecycleHostedService>();   // CR-021
        services.AddHostedService<DispatchModeStartupCheck>();   // CR-028: refuse a mode change while the old mode still has active work
        services.AddHostedService<DatabaseSeedHostedService>();
        if (configuration.GetValue("Runtime:EnableWorkers", true))
        {
            if (configuration.GetValue("Plc:RuntimeEnabled", true)) { services.AddHostedService<PlcRuntimeHostedService>(); services.AddHostedService<HandshakeHostedService>(); services.AddHostedService<BufferSensorHostedService>(); }   // CR-142
            services.AddHostedService<SchedulerHostedService>();
            services.AddHostedService<RoutingHostedService>();   // CR-010
            services.AddHostedService<AgvStatusHostedService>();
            services.AddHostedService<LogMaintenanceHostedService>();   // CR-007
            services.AddHostedService<DiagnosticExportCleanupHostedService>();   // CR-021
            services.AddHostedService<DbHealthMonitorHostedService>();  // CR-007
            services.AddHostedService<HistoryArchiveHostedService>();   // CR-114: automatic history clean-up (off until an Admin sets a number of days)
        }
        return services;
    }
}
