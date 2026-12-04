using AgriSustain.Application.Services.PreOrders;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace AgriSustain.Infrastructure.BackgroundWorkers;

/// <summary>
/// JOB-14: runs <see cref="PreOrderLifecycleService.RunAsync"/> at start-up and then every 30 minutes, so campaigns open
/// on their start day and close after the cut-off day. Screens use the same rule on read, so a late run is harmless.
/// </summary>
public sealed class PreOrderLifecycleWorker(IServiceScopeFactory scopes, ILogger<PreOrderLifecycleWorker> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(30));
        try
        {
            do
            {
                try
                {
                    await using var scope = scopes.CreateAsyncScope();
                    var changed = await scope.ServiceProvider.GetRequiredService<PreOrderLifecycleService>()
                        .RunAsync(stoppingToken);
                    if (changed > 0)
                    {
                        logger.LogInformation("Pre-order lifecycle changed {Count} campaigns", changed);
                    }
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception exception)
                {
                    logger.LogError(exception, "Pre-order lifecycle failed; the next run retries");
                }
            } while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Stopping the host also cancels the wait between runs.
        }
    }
}
