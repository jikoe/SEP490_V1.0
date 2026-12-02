using AgriSustain.Application.Interfaces;
using AgriSustain.Application.Services;
using AgriSustain.Domain.Entities;
using AgriSustain.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace AgriSustain.Infrastructure.BackgroundWorkers;

/// <summary>Only dispatches committed outbox rows. A retry never repeats the contract action.</summary>
public sealed class OfftakeContractNotificationWorker(
    IServiceScopeFactory scopes,
    ILogger<OfftakeContractNotificationWorker> logger
) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(15));
        do
        {
            try
            {
                using var scope = scopes.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<AgriSustainContext>();
                var gateway = scope.ServiceProvider.GetRequiredService<INotificationGateway>();
                DateTime now = DateTime.UtcNow;
                await ApplyDeadlinesAsync(db, now, stoppingToken);
                var ids = await db
                    .Notifications.AsNoTracking()
                    .Where(x =>
                        x.NotificationType == "FarmerOfftakeContract"
                        && x.DeliveryChannel == "Email"
                        && (
                            x.DeliveryStatus == "Pending"
                            || (x.DeliveryStatus == "Failed" && x.SentAt < now.AddMinutes(-2))
                            || (x.DeliveryStatus == "Sending" && x.SentAt < now.AddMinutes(-5))
                        )
                    )
                    .OrderBy(x => x.NotificationId)
                    .Select(x => x.NotificationId)
                    .Take(20)
                    .ToListAsync(stoppingToken);
                foreach (long id in ids)
                {
                    int claimed = await db
                        .Notifications.Where(x =>
                            x.NotificationId == id
                            && (
                                x.DeliveryStatus == "Pending"
                                || x.DeliveryStatus == "Failed"
                                || (x.DeliveryStatus == "Sending" && x.SentAt < now.AddMinutes(-5))
                            )
                        )
                        .ExecuteUpdateAsync(
                            s =>
                                s.SetProperty(x => x.DeliveryStatus, "Sending")
                                    .SetProperty(x => x.SentAt, now),
                            stoppingToken
                        );
                    if (claimed == 0)
                        continue;
                    var notice = await db
                        .Notifications.Include(x => x.User)
                        .SingleAsync(x => x.NotificationId == id, stoppingToken);
                    try
                    {
                        await gateway.SendEmailAsync(
                            notice.User.Email,
                            notice.Title,
                            notice.Content,
                            "offtake-email:" + notice.NotificationId,
                            stoppingToken
                        );
                        notice.DeliveryStatus = "Sent";
                    }
                    catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        notice.DeliveryStatus = "Failed";
                        notice.RetryCount++;
                        logger.LogWarning(
                            "Offtake email {Id} failed ({Type}); scheduled retry retained.",
                            id,
                            ex.GetType().Name
                        );
                    }
                    notice.SentAt = DateTime.UtcNow;
                    await db.SaveChangesAsync(stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogWarning(
                    "Offtake notification queue unavailable ({Type}).",
                    ex.GetType().Name
                );
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
    private static async Task ApplyDeadlinesAsync(
        AgriSustainContext db, DateTime now, CancellationToken ct)
    {
        var ids = await db.B2bcontracts.AsNoTracking().Where(c =>
                (c.Status == "AwaitingDeposit" && c.DepositDueAtUtc <= now)
                || c.ContractVersions.Any(v => v.VersionStatus == "Pending"
                    && v.ResponseDueAtUtc <= now
                    && (c.Status == "Active" && v.VersionNo > c.CurrentVersionNo
                        || v.VersionNo == c.CurrentVersionNo
                        && (c.Status == "PendingApproval" || c.Status == "Proposed"
                            || c.Status == "Pending" || c.Status == "PendingConfirmation"
                            || c.Status == "Negotiating" || c.Status == "UnderNegotiation"))))
            .OrderBy(c => c.B2bcontractId).Select(c => c.B2bcontractId).Take(30).ToListAsync(ct);
        foreach (var id in ids)
        {
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            try
            {
                var contract = await db.B2bcontracts.FromSqlInterpolated(
                        $"SELECT * FROM dbo.B2BContract WITH (UPDLOCK,HOLDLOCK) WHERE B2BContractId={id}")
                    .Include(c => c.ContractVersions).ThenInclude(v => v.ContractMilestones)
                    .Include(c => c.FarmerProfile).Include(c => c.WholesaleBuyerProfile)
                    .Include(c => c.PaymentTransactions).Include(c => c.ContractTerminationRequest)
                    .AsSplitQuery().SingleAsync(ct);
                long[] recipients = [contract.FarmerProfile.UserId, contract.WholesaleBuyerProfile.UserId];
                foreach (var version in contract.ContractVersions.Where(v =>
                    v.VersionStatus == "Pending" && v.ResponseDueAtUtc <= now
                    && (v.VersionNo == contract.CurrentVersionNo && OfftakeContractRules.AwaitingResponse(contract.Status)
                        || (contract.Status == "Active" && v.VersionNo > contract.CurrentVersionNo))))
                {
                    version.VersionStatus = "Expired";
                    if (version.VersionNo == contract.CurrentVersionNo)
                    {
                        contract.Status = "Expired";
                    }
                    db.Notifications.AddRange(OfftakeContractNotices.Create(contract, recipients,
                        "MSG-OC-09", $"expire:{id}:{version.VersionNo}", now, $"Phiên bản {version.VersionNo}."));
                    RecordDeadline(db, contract, "ProposalExpired", version.VersionNo, now);
                }
                if (contract.Status == "AwaitingDeposit" && contract.DepositDueAtUtc <= now
                    && OfftakeContractRules.DepositPaid(contract) < contract.DepositAmount)
                {
                    contract.Status = "Cancelled";
                    contract.CancellationReason = "DepositOverdue";
                    if (OfftakeTermination.IsOpen(contract.ContractTerminationRequest))
                    {
                        contract.ContractTerminationRequest!.RequestStatus = "Cancelled";
                        contract.ContractTerminationRequest.ResolvedAt = now;
                    }
                    db.Notifications.AddRange(OfftakeContractNotices.Create(contract, recipients,
                        "MSG-OC-10", $"deposit-overdue:{id}:{contract.CurrentVersionNo}", now));
                    RecordDeadline(db, contract, "DepositOverdue", contract.CurrentVersionNo, now);
                }
                await db.SaveChangesAsync(ct);
                await transaction.CommitAsync(ct);
            }
            finally
            {
                db.ChangeTracker.Clear();
            }
        }
    }

    private static void RecordDeadline(AgriSustainContext db, B2bcontract contract, string action,
        int version, DateTime now)
    {
        db.AuditLogs.Add(new AuditLog
        {
            EntityType = "FarmerOfftakeContract",
            EntityId = contract.B2bcontractId,
            Action = action,
            NewValue = System.Text.Json.JsonSerializer.Serialize(new { Version = version, contract.Status }),
            OccurredAt = now,
        });
    }
}
