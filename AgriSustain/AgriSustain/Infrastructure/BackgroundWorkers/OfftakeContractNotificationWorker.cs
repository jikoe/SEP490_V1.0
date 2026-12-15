using System.Text.Json;
using AgriSustain.Application.Common;
using AgriSustain.Application.Interfaces;
using AgriSustain.Application.Services;
using AgriSustain.Domain.Entities;
using AgriSustain.Infrastructure.Data;
using AgriSustain.Infrastructure.Repositories;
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
        // Keyset paging: processed records may remain eligible on subsequent scans.
        long cursor = 0;
        while (true)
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
                .Where(c => c.B2bcontractId > cursor)
                .OrderBy(c => c.B2bcontractId).Select(c => c.B2bcontractId).Take(30).ToListAsync(ct);
            if (ids.Count == 0) break;
            cursor = ids[^1];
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
                            contract, OfftakeWorkflowMessages.DepositOverdue, now);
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
                            count = OfftakeTermination.QueueUnilateralFarmerRefunds(contract, request, now);
                        }
                        else
                        {
                            var payouts = OfftakeTermination.QueueFarmerPayout(contract, request, request.RequestedByUserId,
                                OfftakeWorkflowMessages.FarmerPayoutReason, now);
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

        if (!proposalsOnly)
        {
            await ApplyOperationalSlasAsync(db, now, ct);
        }
    }

    private static async Task ApplyOperationalSlasAsync(
        AgriSustainContext db, DateTime now, CancellationToken ct)
    {
        try
        {
            await NotifyOverdueInspectionsAsync(db, now, ct);
            await AutoRejectExpiredDeliveryProposalsAsync(db, now, ct);
            await NotifyExpiredBilateralDisputesAsync(db, now, ct);
            await NotifyOverdueSupportDisputesAsync(db, now, ct);
            await ProcessOverdueFinalInvoicesAsync(db, now, ct);
            await ProcessDepositRefundSlasAsync(db, now, ct);
        }
        finally
        {
            db.ChangeTracker.Clear();
        }
    }

    private static async Task NotifyOverdueInspectionsAsync(
        AgriSustainContext db, DateTime now, CancellationToken ct)
    {
        var cutoff = now.Subtract(OfftakeContractRules.InspectionWindow);
        long cursor = 0;
        while (true)
        {
            var shipments = await db.Shipments.AsNoTracking()
                .Where(s => s.ShippedAt != null && s.ShippedAt <= cutoff && s.ReceivedAt == null
                    && (s.ShipmentStatus == "InTransit" || s.ShipmentStatus == "Shipping" || s.ShipmentStatus == "Delivered")
                    && s.SellerOrder.B2bcontract != null
                    && (s.SellerOrder.B2bcontract.Status == "Active" || s.SellerOrder.B2bcontract.Status == "Terminated")
                    && s.ShipmentItems.Any()
                    && s.ShipmentItems.All(i => i.ReceivedQuantity == null && i.ReconciliationStatus == "Pending"))
                .Include(s => s.SellerOrder).ThenInclude(o => o.B2bcontract!).ThenInclude(c => c.FarmerProfile)
                .Include(s => s.SellerOrder).ThenInclude(o => o.B2bcontract!).ThenInclude(c => c.WholesaleBuyerProfile)
                .Where(s => s.ShipmentId > cursor)
                .OrderBy(s => s.ShipmentId)
                .Take(30)
                .ToListAsync(ct);
            if (shipments.Count == 0) break;
            cursor = shipments[^1].ShipmentId;

            foreach (var shipment in shipments)
            {
                var contract = shipment.SellerOrder.B2bcontract!;
                var hasTicket = await db.DisputeTickets.AsNoTracking().AnyAsync(t =>
                    t.DisputeReason == OfftakeDisputeRepository.Reason
                    && (t.ShipmentId == shipment.ShipmentId
                        || (t.ShipmentId == null && t.SellerOrderId == shipment.SellerOrderId)), ct);
                if (hasTicket) continue;

                var eventKey = $"inspection-overdue:{shipment.ShipmentId}";
                if (await NoticeExistsAsync(db, contract.B2bcontractId, eventKey, ct)) continue;

                db.Notifications.AddRange(OfftakeContractNotices.Create(contract,
                    [contract.WholesaleBuyerProfile.UserId, contract.FarmerProfile.UserId],
                    "MSG-OC-34", eventKey, now, $"Lô giao #{shipment.ShipmentId}."));
                await db.SaveChangesAsync(ct);
                db.ChangeTracker.Clear();
            }
        }
    }

    private static async Task AutoRejectExpiredDeliveryProposalsAsync(
        AgriSustainContext db, DateTime now, CancellationToken ct)
    {
        var cutoff = now.Subtract(OfftakeContractRules.ProposalResponseWindow);
        long cursor = 0;
        while (true)
        {
            var candidateIds = await db.B2bcontracts.AsNoTracking()
                .Where(c => c.Status == "Active" && c.B2bcontractId > cursor
                    && db.AuditLogs.Any(a => a.EntityType == "FarmerOfftakeContract"
                        && a.EntityId == c.B2bcontractId
                        && (a.Action == "Delay" || a.Action == OfftakeDeliveryProposals.ShortageAction)
                        && a.OccurredAt <= cutoff))
                .OrderBy(c => c.B2bcontractId)
                .Select(c => c.B2bcontractId)
                .Take(50)
                .ToListAsync(ct);
            if (candidateIds.Count == 0) break;
            cursor = candidateIds[^1];

            var auditRows = await db.AuditLogs.AsNoTracking()
                .Where(a => a.EntityType == "FarmerOfftakeContract" && a.EntityId != null
                    && candidateIds.Contains(a.EntityId.Value)
                    && (a.Action == "Delay" || a.Action == OfftakeDeliveryProposals.ShortageAction
                        || a.Action == OfftakeScheduleService.DecisionAction
                        || a.Action == OfftakeContractRules.ShortageSettledAction))
                .OrderBy(a => a.AuditLogId)
                .ToListAsync(ct);

            var dueContractIds = auditRows.GroupBy(a => a.EntityId!.Value)
                .Where(g => OfftakeDeliveryProposals.Read(g)
                    .Any(p => p.Status == "Pending" && p.ResponseDeadlineAt <= now))
                .Select(g => g.Key)
                .ToList();

            foreach (var id in dueContractIds)
            {
                await using var transaction = await db.Database.BeginTransactionAsync(ct);
                try
                {
                    var contract = await db.B2bcontracts.FromSqlInterpolated(
                            $"SELECT * FROM dbo.B2BContract WITH (UPDLOCK,HOLDLOCK) WHERE B2BContractId={id}")
                        .Include(c => c.ContractVersions).ThenInclude(v => v.ContractMilestones)
                        .Include(c => c.FarmerProfile).Include(c => c.WholesaleBuyerProfile)
                        .AsSplitQuery()
                        .SingleOrDefaultAsync(ct);
                    if (contract is not { Status: "Active" })
                    {
                        await transaction.CommitAsync(ct);
                        continue;
                    }

                    var history = await OfftakeRepository.DeliveryProposalAudit(db.AuditLogs.AsNoTracking(), id)
                        .OrderBy(a => a.AuditLogId).ToListAsync(ct);
                    var expired = OfftakeDeliveryProposals.Read(history)
                        .Where(p => p.Status == "Pending" && p.ResponseDeadlineAt <= now)
                        .ToList();
                    if (expired.Count == 0)
                    {
                        await transaction.CommitAsync(ct);
                        continue;
                    }

                    var version = contract.ContractVersions.SingleOrDefault(v => v.VersionNo == contract.CurrentVersionNo);
                    long[] recipients = [contract.FarmerProfile.UserId, contract.WholesaleBuyerProfile.UserId];
                    foreach (var proposal in expired)
                    {
                        var milestone = version?.ContractMilestones
                            .FirstOrDefault(m => m.ContractMilestoneId == proposal.MilestoneId);
                        var currentDue = milestone?.DueDate ?? proposal.Date ?? DateOnly.FromDateTime(now.AddHours(7));
                        bool shortage = proposal.ProposalType == OfftakeDeliveryProposals.ShortageType;
                        var autoReason = shortage
                            ? OfftakeWorkflowMessages.ShortageAutoRejected
                            : OfftakeWorkflowMessages.RescheduleAutoRejected;
                        var outcome = new OfftakeScheduleService.ScheduleOutcome(
                            proposal.Id, false, autoReason, currentDue, currentDue);
                        db.AuditLogs.Add(new AuditLog
                        {
                            EntityType = "FarmerOfftakeContract",
                            EntityId = id,
                            PerformedByUserId = null,
                            Action = OfftakeScheduleService.DecisionAction,
                            Reason = autoReason,
                            NewValue = JsonSerializer.Serialize(outcome),
                            OccurredAt = now,
                        });
                        db.Notifications.AddRange(OfftakeContractNotices.Create(contract, recipients,
                            shortage ? "MSG-OC-36" : "MSG-OC-35", $"schedule-auto-reject:{proposal.Id}", now,
                            milestone is null ? null : $"Đợt giao: {milestone.MilestoneTitle}."));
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
    }

    private static async Task NotifyExpiredBilateralDisputesAsync(
        AgriSustainContext db, DateTime now, CancellationToken ct)
    {
        var cutoff = now.Subtract(OfftakeDisputeService.ReplyWindow);
        long cursor = 0;
        while (true)
        {
            var tickets = await db.DisputeTickets.AsNoTracking()
                .Where(t => t.DisputeReason == OfftakeDisputeRepository.Reason
                    && t.B2bcontractId != null
                    && t.SupportReferredAt == null
                    && t.TicketStatus != "Resolved" && t.TicketStatus != "Closed" && t.TicketStatus != "Rejected"
                    && (t.LastPartyReplyAt ?? t.CreatedAt) <= cutoff)
                .Include(t => t.B2bcontract!).ThenInclude(c => c.FarmerProfile)
                .Include(t => t.B2bcontract!).ThenInclude(c => c.WholesaleBuyerProfile)
                .Where(t => t.DisputeTicketId > cursor)
                .OrderBy(t => t.DisputeTicketId)
                .Take(30)
                .ToListAsync(ct);
            if (tickets.Count == 0) break;
            cursor = tickets[^1].DisputeTicketId;

            foreach (var ticket in tickets)
            {
                var contract = ticket.B2bcontract!;
                var anchor = DateTime.SpecifyKind(ticket.LastPartyReplyAt ?? ticket.CreatedAt, DateTimeKind.Utc);
                var eventKey = $"dsp-bilateral-expired:{ticket.DisputeTicketId}:{anchor.Ticks}";
                if (await NoticeExistsAsync(db, contract.B2bcontractId, eventKey, ct)) continue;

                db.Notifications.AddRange(OfftakeContractNotices.Create(contract,
                    [contract.FarmerProfile.UserId, contract.WholesaleBuyerProfile.UserId],
                    "MSG-OC-37", eventKey, now, $"DSP-{ticket.DisputeTicketId}."));
                await db.SaveChangesAsync(ct);
                db.ChangeTracker.Clear();
            }
        }
    }

    private static async Task NotifyOverdueSupportDisputesAsync(
        AgriSustainContext db, DateTime now, CancellationToken ct)
    {
        long cursor = 0;
        while (true)
        {
            var tickets = await db.DisputeTickets.AsNoTracking()
                .Where(t => t.DisputeReason == OfftakeDisputeRepository.Reason
                    && t.B2bcontractId != null
                    && t.SupportReferredAt != null
                    && t.TicketStatus != "Resolved" && t.TicketStatus != "Closed" && t.TicketStatus != "Rejected")
                .Include(t => t.DisputeEvidenceRequests)
                .Include(t => t.B2bcontract!).ThenInclude(c => c.FarmerProfile)
                .Include(t => t.B2bcontract!).ThenInclude(c => c.WholesaleBuyerProfile)
                .Where(t => t.DisputeTicketId > cursor)
                .OrderBy(t => t.DisputeTicketId)
                .Take(50)
                .ToListAsync(ct);
            if (tickets.Count == 0) break;
            cursor = tickets[^1].DisputeTicketId;

            List<long>? supportUsers = null;
            foreach (var ticket in tickets)
            {
                if (OfftakeDisputeService.DecisionReadyAt(ticket, now) is not DateTime readyAt
                    || readyAt.Add(OfftakeDisputeService.SupportDecisionSla) > now)
                    continue;

                var contract = ticket.B2bcontract!;
                var eventKey = $"dsp-support-sla:{ticket.DisputeTicketId}:{readyAt.Ticks}";
                if (await NoticeExistsAsync(db, contract.B2bcontractId, eventKey, ct)) continue;

                IEnumerable<long> recipients;
                if (ticket.AssignedStaffUserId is long staffId)
                {
                    recipients = [staffId];
                }
                else
                {
                    supportUsers ??= await db.Users.AsNoTracking()
                        .Where(u => u.Status == "Active" && OfftakeReviewRepository.SupportRoles.Contains(u.Role))
                        .Select(u => u.UserId).ToListAsync(ct);
                    recipients = supportUsers;
                }
                var detail = $"DSP-{ticket.DisputeTicketId}. Đủ điều kiện kết luận từ {readyAt.AddHours(7):dd/MM/yyyy HH:mm}.";
                db.Notifications.AddRange(OfftakeContractNotices.Create(contract, recipients, "MSG-CS-12", eventKey, now, detail));
                await db.SaveChangesAsync(ct);
                db.ChangeTracker.Clear();
            }
        }
    }

    private static async Task ProcessOverdueFinalInvoicesAsync(
        AgriSustainContext db, DateTime now, CancellationToken ct)
    {
        long cursor = 0;
        while (true)
        {
            var invoices = await db.Invoices
                .Where(i => i.InvoiceNumber.StartsWith("OFT-INV-")
                    && (i.InvoiceStatus == "Issued" || i.InvoiceStatus == "PartiallyPaid")
                    && i.ContractMilestone != null
                    && i.ContractMilestone.PaidAmount < i.ContractMilestone.Amount
                    && (i.ContractMilestone.B2bcontract.Status == "Active"
                        || i.ContractMilestone.B2bcontract.Status == "Terminated")
                    && i.ContractMilestone.ContractVersion.VersionNo == i.ContractMilestone.B2bcontract.CurrentVersionNo)
                .Include(i => i.ContractMilestone!).ThenInclude(m => m.B2bcontract).ThenInclude(c => c.FarmerProfile)
                .Include(i => i.ContractMilestone!).ThenInclude(m => m.B2bcontract).ThenInclude(c => c.WholesaleBuyerProfile)
                .Where(i => i.InvoiceId > cursor)
                .OrderBy(i => i.InvoiceId)
                .Take(50)
                .ToListAsync(ct);
            if (invoices.Count == 0) break;
            cursor = invoices[^1].InvoiceId;

            foreach (var invoice in invoices)
            {
                var milestone = invoice.ContractMilestone!;
                var overdueAt = OfftakeContractRules.EffectiveInvoiceDeadline(invoice, milestone.DueDate);
                if (overdueAt > now) continue;

                var contract = milestone.B2bcontract;
                bool changed = false;
                if (milestone.PaymentStatus is not ("Overdue" or "Paid"))
                {
                    milestone.PaymentStatus = "Overdue";
                    changed = true;
                }

                long[] recipients = [contract.WholesaleBuyerProfile.UserId, contract.FarmerProfile.UserId];
                var outstanding = milestone.Amount - milestone.PaidAmount;
                var initialKey = $"invoice-overdue:{invoice.InvoiceId}";
                if (!await NoticeExistsAsync(db, contract.B2bcontractId, initialKey, ct))
                {
                    db.Notifications.AddRange(OfftakeContractNotices.Create(contract, recipients, "MSG-OC-38",
                        initialKey, now, $"Hóa đơn {invoice.InvoiceNumber}, hạn {OfftakeContractRules.FormatVietnamDeadline(overdueAt)} (giờ Việt Nam), còn phải thanh toán {outstanding:N0} đ."));
                    changed = true;
                }

                if (overdueAt.Add(OfftakeContractRules.InvoiceOverdueReminderWindow) <= now)
                {
                    var reminderKey = $"invoice-overdue-24h:{invoice.InvoiceId}";
                    if (!await NoticeExistsAsync(db, contract.B2bcontractId, reminderKey, ct))
                    {
                        db.Notifications.AddRange(OfftakeContractNotices.Create(contract, recipients, "MSG-OC-38",
                            reminderKey, now,
                            $"Nhắc lại sau 24 giờ quá hạn: hóa đơn {invoice.InvoiceNumber}, còn phải thanh toán {outstanding:N0} đ. Nông dân đã có thể gửi yêu cầu hỗ trợ công nợ."));
                        changed = true;
                    }
                }

                if (changed)
                {
                    await db.SaveChangesAsync(ct);
                }
            }
            db.ChangeTracker.Clear();
        }
    }

    private static async Task ProcessDepositRefundSlasAsync(
        AgriSustainContext db, DateTime now, CancellationToken ct)
    {
        long cursor = 0;
        while (true)
        {
            var refunds = await new OfftakeDepositRefundRepository(db).Details().AsNoTrackingWithIdentityResolution()
                .Where(x => x.RefundStatus == RefundTransaction.StatusPending
                    || x.RefundStatus == RefundTransaction.StatusProcessing
                    || x.RefundStatus == RefundTransaction.StatusNeedsReconciliation)
                .Where(x => x.RefundTransactionId > cursor)
                .OrderBy(x => x.RefundTransactionId)
                .Take(50)
                .ToListAsync(ct);
            if (refunds.Count == 0) break;
            cursor = refunds[^1].RefundTransactionId;

            List<long>? financeUsers = null;
            foreach (var refund in refunds)
            {
                var payment = refund.PaymentTransaction;
                var contract = payment.B2bcontract!;
                if (refund.RefundStatus == RefundTransaction.StatusPending && !refund.ReceiverAccountProvidedAt.HasValue)
                {
                    if (refund.OfftakeCreatedAtUtc is not DateTime createdAt
                        || createdAt.Add(OfftakeContractRules.AccountConfirmationReminderWindow) > now) continue;

                    var eventKey = $"refund-account-72h:{refund.RefundTransactionId}";
                    if (await NoticeExistsAsync(db, contract.B2bcontractId, eventKey, ct)) continue;

                    var beneficiary = refund.PaysFarmer
                        ? contract.FarmerProfile.UserId
                        : contract.WholesaleBuyerProfile.UserId;
                    db.Notifications.AddRange(OfftakeContractNotices.Create(contract, [beneficiary], "MSG-OC-39",
                        eventKey, now, $"Phiếu {refund.RefundCode} ({refund.Amount:N0} đ)."));
                    await db.SaveChangesAsync(ct);
                    db.ChangeTracker.Clear();
                }
                else if (refund.HasReceivingAccount && refund.ReceiverAccountProvidedAt.HasValue)
                {
                    if (refund.IsPending && !OfftakeDepositRefundService.FundsAvailable(refund))
                    {
                        if (refund.SettlementReadyAtUtc.HasValue)
                            await db.RefundTransactions.Where(r => r.RefundTransactionId == refund.RefundTransactionId
                                && r.RefundStatus == RefundTransaction.StatusPending
                                && r.SettlementReadyAtUtc == refund.SettlementReadyAtUtc)
                                .ExecuteUpdateAsync(set => set.SetProperty(r => r.SettlementReadyAtUtc, (DateTime?)null), ct);
                        continue;
                    }
                    if (refund.SettlementReadyAtUtc is null)
                    {
                        // Legacy tickets start on first verified observation, never from an inferred payment date.
                        await db.RefundTransactions.Where(r => r.RefundTransactionId == refund.RefundTransactionId
                            && r.SettlementReadyAtUtc == null && r.RefundStatus == refund.RefundStatus)
                            .ExecuteUpdateAsync(set => set.SetProperty(r => r.SettlementReadyAtUtc, now), ct);
                        continue;
                    }
                    var slaDueAt = OfftakeContractRules.AddWorkingDaysEndUtc(
                        refund.SettlementReadyAtUtc.Value, OfftakeContractRules.FinanceRefundSlaWorkingDays);
                    if (slaDueAt > now) continue;

                    var eventKey = $"refund-finance-sla:{refund.RefundTransactionId}";
                    if (await NoticeExistsAsync(db, contract.B2bcontractId, eventKey, ct)) continue;

                    financeUsers ??= await db.Users.AsNoTracking()
                        .Where(u => u.Role == "FinanceStaff" && u.Status == "Active")
                        .Select(u => u.UserId).ToListAsync(ct);
                    var detail = $"Phiếu {refund.RefundCode} ({refund.Amount:N0} đ), hạn SLA: {OfftakeContractRules.FormatVietnamDeadline(slaDueAt)}.";
                    db.Notifications.AddRange(OfftakeContractNotices.Create(contract, financeUsers, "MSG-OC-40",
                        eventKey, now, detail));
                    await db.SaveChangesAsync(ct);
                    db.ChangeTracker.Clear();
                }
            }
        }
    }

    private static Task<bool> NoticeExistsAsync(
        AgriSustainContext db, long contractId, string eventKey, CancellationToken ct)
    {
        var payload = JsonSerializer.Serialize(new { EventKey = eventKey });
        return db.Notifications.AsNoTracking().AnyAsync(n =>
            n.NotificationType == "FarmerOfftakeContract"
            && n.RelatedRecordType == "B2BContract"
            && n.RelatedRecordId == contractId
            && n.PayloadJson == payload, ct);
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
