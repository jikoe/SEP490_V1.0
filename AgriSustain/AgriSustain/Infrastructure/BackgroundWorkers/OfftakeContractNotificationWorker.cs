using AgriSustain.Application.Common;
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
    internal static async Task ApplyDeadlinesAsync(
        AgriSustainContext db, DateTime now, CancellationToken ct, bool proposalsOnly = false)
    {
        var ids = await db.B2bcontracts.AsNoTracking().Where(c =>
                (!proposalsOnly && ((c.Status == "AwaitingDeposit" && c.DepositDueAtUtc <= now)
                || (c.Status == "Terminated"
                    && c.TerminationRequests.Any(t => t.RequestKind == "Unilateral"
                        && t.SettlementAmount == null)
                    && !c.DisputeTickets.Any(t => t.DisputeReason == "ContractDeliveryDiscrepancy"
                        && t.TicketStatus != "Resolved" && t.TicketStatus != "Closed" && t.TicketStatus != "Rejected")
                    && (c.TerminationRequests.Any(t => t.RequestKind == "Unilateral" && t.SettlementAmount == null
                            && t.RequestedByUserId != c.FarmerProfile.UserId)
                        || !c.SellerOrders.SelectMany(o => o.Shipments).Any(sh => sh.ShippedAt != null
                            && sh.ShipmentItems.Any(i => i.ReconciliationStatus != "Accepted" && i.ReconciliationStatus != "Resolved"))
                        && !c.ContractVersions.SelectMany(v => v.ContractMilestones).SelectMany(m => m.Invoices)
                            .Any(i => i.InvoiceStatus == "Issued" || i.InvoiceStatus == "PartiallyPaid")))))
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
                    .Include(c => c.ContractVersions).ThenInclude(v => v.ContractMilestones).ThenInclude(m => m.Invoices)
                    .Include(c => c.DisputeTickets)
                    .Include(c => c.SellerOrders).ThenInclude(o => o.Shipments).ThenInclude(sh => sh.ShipmentItems)
                    .Include(c => c.FarmerProfile).Include(c => c.WholesaleBuyerProfile)
                    .Include(c => c.PaymentTransactions).ThenInclude(p => p.RefundTransactions)
                    .Include(c => c.PaymentTransactions).ThenInclude(p => p.ContractDepositAllocations)
                        .ThenInclude(a => a.PaymentInvoiceAllocations)
                    .Include(c => c.TerminationRequests)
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
                if (!proposalsOnly && contract.Status == "AwaitingDeposit" && contract.DepositDueAtUtc <= now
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
                    var refunds = OfftakeTermination.QueueOverdueRefunds(
                        contract, OfftakeWorkflowMessages.DepositOverdue);
                    if (refunds.Count > 0)
                    {
                        db.RefundTransactions.AddRange(refunds);
                        var finance = await db.Users.Where(u =>
                                u.Role == "FinanceStaff" && u.Status == "Active")
                            .Select(u => u.UserId).ToListAsync(ct);
                        db.Notifications.AddRange(OfftakeContractNotices.Create(contract, finance,
                            "MSG-OC-14", $"overdue-refund:{id}", now));
                        db.Notifications.AddRange(OfftakeContractNotices.Create(contract,
                            [contract.WholesaleBuyerProfile.UserId], "MSG-OC-19",
                            $"overdue-refund-account:{id}", now));
                    }

                    RecordDeadline(db, contract, "DepositOverdue", contract.CurrentVersionNo, now);
                }
                // UC-FIN-10: resume the deposit settlement once nothing blocks it any more. A buyer termination
                // pays the Farmer as soon as no DSP case is open (Agreed or Resolved by Support); a Farmer
                // termination refunds the buyer only after every delivery, invoice and DSP is settled.
                if (!proposalsOnly && contract.Status == "Terminated" &&
                    contract.ContractTerminationRequest is { SettlementAmount: null } request &&
                    request.RequestKind == "Unilateral" &&
                    !(request.RequestedByUserId == contract.FarmerProfile.UserId
                        ? OfftakeTermination.HasOutstandingSettlement(contract)
                        : OfftakeTermination.HasOpenDeliveryDispute(contract)))
                {
                    var byFarmer = request.RequestedByUserId == contract.FarmerProfile.UserId;
                    int count;
                    if (byFarmer)
                    {
                        count = OfftakeTermination.QueueUnilateralFarmerRefunds(contract, request);
                    }
                    else
                    {
                        var payouts = OfftakeTermination.QueueFarmerPayout(contract, request, request.RequestedByUserId,
                            OfftakeWorkflowMessages.FarmerPayoutReason);
                        count = payouts.Count;
                        request.SettlementAmount = payouts.Sum(p => p.Amount);
                    }
                    if (count > 0)
                    {
                        var finance = await db.Users.Where(u => u.Role == "FinanceStaff" && u.Status == "Active")
                            .Select(u => u.UserId).ToListAsync(ct);
                        db.Notifications.AddRange(OfftakeContractNotices.Create(contract, finance,
                            "MSG-OC-14", $"unilateral-refund:{id}", now));
                        // The beneficiary confirms the receiving account: the buyer for a refund, the Farmer for a payout.
                        var recipient = byFarmer ? contract.WholesaleBuyerProfile.UserId : contract.FarmerProfile.UserId;
                        db.Notifications.AddRange(OfftakeContractNotices.Create(contract,
                            [recipient], byFarmer ? "MSG-OC-19" : "MSG-OC-31", $"unilateral-account:{id}", now));
                    }
                    request.SettlementAmount ??= 0;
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
