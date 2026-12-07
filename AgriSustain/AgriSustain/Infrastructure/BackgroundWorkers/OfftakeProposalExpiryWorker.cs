using AgriSustain.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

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
                await db.B2bcontracts.Where(c => (c.Status == "PendingApproval" || c.Status == "Negotiating"
                    || c.Status == "UnderNegotiation") && c.ContractVersions.Any(v =>
                        v.VersionNo == c.CurrentVersionNo && v.VersionStatus == "Pending" && v.ResponseDueAtUtc <= now))
                    .ExecuteUpdateAsync(set => set.SetProperty(c => c.Status, "Expired"), stoppingToken);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError(ex, "Could not expire overdue offtake proposals");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
