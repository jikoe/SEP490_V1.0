using AgriSustain.Infrastructure.Data;

namespace AgriSustain.Infrastructure.BackgroundWorkers;

public sealed class OfftakeProposalExpiryWorker(IServiceScopeFactory scopes, TimeProvider clock,
    ILogger<OfftakeProposalExpiryWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        do
        {
            try
            {
                using var scope = scopes.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<AgriSustainContext>();
                var now = clock.GetUtcNow().UtcDateTime;
                await OfftakeContractNotificationWorker.ApplyDeadlinesAsync(
                    db, now, stoppingToken, proposalsOnly: true);

            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError(ex, "Could not expire overdue offtake proposals");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
