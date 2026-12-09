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

        // GBR-39: confirmed orders that have not left the farm in time.
        await RunPassAsync(
            "Dispatch deadline",
            (rules, now) => now.AddHours(-(rules.FarmerDispatchHours - rules.FarmerDispatchReminderHours)),
            (repository, cutoff, ct) => repository.ConfirmedUndispatchedRetailSellerOrderIdsAsync(cutoff, BatchSize, ct),
            (service, id, ct) => service.EnforceDispatchDeadlineAsync(id, ct),
            cancellationToken
        );

        // BR-CN-02: cancellation requests the farm has not answered in time.
        await RunPassAsync(
            "Cancel request timeout",
            (rules, now) => now.AddHours(-rules.CancelRequestResponseHours),
            (repository, cutoff, ct) => repository.PendingCancelRequestSellerOrderIdsAsync(cutoff, BatchSize, ct),
            (service, id, ct) => service.EnforceCancelRequestTimeoutAsync(id, ct),
            cancellationToken
        );
    }

    /// <summary>One deadline pass: find the candidate ids, then enforce each in its own scope so one failure does not
    /// stop the others.</summary>
    private async Task RunPassAsync(
        string name,
        Func<FulfillmentRules, DateTime, DateTime> cutoff,
        Func<IOrderRepository, DateTime, CancellationToken, Task<IReadOnlyList<long>>> find,
        Func<OrderFulfillmentService, long, CancellationToken, Task<OrderFulfillmentService.DeadlineOutcome>> enforce,
        CancellationToken cancellationToken
    )
    {
        IReadOnlyList<long> ids;
        await using (var scope = scopes.CreateAsyncScope())
        {
            var rules = scope.ServiceProvider.GetRequiredService<FulfillmentRules>();
            ids = await find(
                scope.ServiceProvider.GetRequiredService<IOrderRepository>(),
                cutoff(rules, clock.GetUtcNow().UtcDateTime),
                cancellationToken
            );
        }

        int reminded = 0, cancelled = 0;
        foreach (long id in ids)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var outcome = await enforce(
                    scope.ServiceProvider.GetRequiredService<OrderFulfillmentService>(), id, cancellationToken);
                if (outcome == OrderFulfillmentService.DeadlineOutcome.Reminded)
                    reminded++;
                else if (outcome == OrderFulfillmentService.DeadlineOutcome.Cancelled)
                    cancelled++;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "{Pass} check failed for seller order {SellerOrderId}", name, id);
            }
        }

        if (reminded + cancelled > 0)
        {
            logger.LogInformation("{Pass}: reminded {Reminded}, cancelled {Cancelled} seller orders",
                name, reminded, cancelled);
        }
    }
}
