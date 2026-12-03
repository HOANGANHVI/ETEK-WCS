using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using WCS.Application.History;

namespace WCS.Runtime;

/// <summary>
/// CR-114: runs the automatic history clean-up every 10 minutes (the first pass 2 minutes after start). With 0 days configured (the default) a pass does nothing.
/// Errors are logged and never stop the loop or the host.
/// </summary>
public sealed class HistoryArchiveHostedService(IServiceScopeFactory scopes, ILogger<HistoryArchiveHostedService> logger) : BackgroundService
{
    private static readonly TimeSpan FirstDelay = TimeSpan.FromMinutes(2), Interval = TimeSpan.FromMinutes(10);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try { await Task.Delay(FirstDelay, stoppingToken); } catch (OperationCanceledException) { return; }
        using var timer = new PeriodicTimer(Interval);
        do
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<HistoryArchiveService>().AutoArchiveAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "History clean-up failed");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
