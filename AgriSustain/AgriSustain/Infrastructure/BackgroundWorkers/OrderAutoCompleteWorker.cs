using AgriSustain.Application.Services.Orders;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace AgriSustain.Infrastructure.BackgroundWorkers;

/// <summary>GBR-33: completes retail orders the RetailCustomer did not confirm within the waiting period.</summary>
public sealed class OrderAutoCompleteWorker(IServiceScopeFactory scopes,
    ILogger<OrderAutoCompleteWorker> logger) : BackgroundService
{
    /// <summary>
    /// Hosted-service loop: every 10 minutes runs <see cref="OrderAutoCompleteService.CompleteDueOrdersAsync"/> in a
    /// new scope; an error is logged and the next tick retries.
    /// </summary>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(10));
        try
        {
            do
            {
                try
                {
                    await using var scope = scopes.CreateAsyncScope();
                    int completed = await scope.ServiceProvider.GetRequiredService<OrderAutoCompleteService>()
                        .CompleteDueOrdersAsync(stoppingToken);
                    if (completed > 0)
                    {
                        logger.LogInformation("Auto-completed {Count} retail orders", completed);
                    }
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception exception)
                {
                    logger.LogError(exception, "Order auto-complete failed; next run will retry");
                }
            } while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Stopping the host also cancels the wait between runs.
        }
    }
}
