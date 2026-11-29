using AgriSustain.Infrastructure.Payments;

namespace AgriSustain.Infrastructure.BackgroundWorkers;

public sealed class OfftakePaymentReconciliationWorker(
    IServiceScopeFactory scopes, ILogger<OfftakePaymentReconciliationWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(10));
        do
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<SePayOfftakePaymentReconciler>()
                    .ReconcileAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (HttpRequestException ex) when (ex.StatusCode.HasValue)
            {
                logger.LogWarning("SePay Offtake payment lookup returned HTTP {StatusCode}.", (int)ex.StatusCode.Value);
            }
            catch (Exception ex)
            {
                logger.LogWarning("SePay Offtake payment lookup unavailable ({Type}).", ex.GetType().Name);
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
