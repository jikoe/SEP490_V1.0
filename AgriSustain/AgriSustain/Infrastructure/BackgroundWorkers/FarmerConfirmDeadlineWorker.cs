using AgriSustain.Application.Interfaces;
using AgriSustain.Application.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace AgriSustain.Infrastructure.BackgroundWorkers;

/// <summary>
/// GBR-38: reminds farms about paid retail orders they have not confirmed and cancels, with a pending refund, the
/// orders still unconfirmed when the deadline passes.
/// </summary>
public sealed class FarmerConfirmDeadlineWorker(
    IServiceScopeFactory scopes,
    TimeProvider clock,
    ILogger<FarmerConfirmDeadlineWorker> logger
) : BackgroundService
{
    private const int BatchSize = 100;

    /// <summary>
    /// Hosted-service loop: every 5 minutes runs <see cref="RunOnceAsync"/>; an error is logged and the next run
    /// retries.
    /// </summary>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(5));
        try
        {
            do
            {
                try
                {
                    await RunOnceAsync(stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception exception)
                {
                    logger.LogError(exception, "Farmer confirm deadline check failed; next run will retry");
                }
            } while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Stopping the host also cancels the wait between runs.
        }
    }

    /// <summary>
    /// Finds seller orders paid long enough ago to be inside the reminder window or past the deadline, then checks
    /// each one in its own scope and transaction, so one failing order does not block the others.
    /// </summary>
    public async Task RunOnceAsync(CancellationToken cancellationToken)
    {
        IReadOnlyList<long> ids;
        await using (var scope = scopes.CreateAsyncScope())
        {
            var rules = scope.ServiceProvider.GetRequiredService<FulfillmentRules>();
            int waitBeforeCheck = rules.FarmerConfirmHours - rules.FarmerConfirmReminderHours;
            DateTime paidBefore = clock.GetUtcNow().UtcDateTime.AddHours(-waitBeforeCheck);
            ids = await scope
                .ServiceProvider.GetRequiredService<IOrderRepository>()
                .PaidUnconfirmedRetailSellerOrderIdsAsync(paidBefore, BatchSize, cancellationToken);
        }

        int reminded = 0, cancelled = 0;
        foreach (long id in ids)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var outcome = await scope
                    .ServiceProvider.GetRequiredService<OrderFulfillmentService>()
                    .EnforceConfirmDeadlineAsync(id, cancellationToken);
                if (outcome == OrderFulfillmentService.ConfirmDeadlineOutcome.Reminded)
                    reminded++;
                else if (outcome == OrderFulfillmentService.ConfirmDeadlineOutcome.Cancelled)
                    cancelled++;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "Confirm deadline check failed for seller order {SellerOrderId}", id);
            }
        }

        if (reminded + cancelled > 0)
        {
            logger.LogInformation(
                "Confirm deadline: reminded {Reminded} farms, cancelled {Cancelled} seller orders",
                reminded,
                cancelled
            );
        }
    }
}
