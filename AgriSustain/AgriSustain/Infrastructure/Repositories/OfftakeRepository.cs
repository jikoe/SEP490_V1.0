using System.Text.Json;
using AgriSustain.Application.DTOs.Offtake;
using AgriSustain.Application.Interfaces;
using AgriSustain.Application.Services;
using AgriSustain.Application.Services.Finance;
using AgriSustain.Application.Services.PreOrders;
using AgriSustain.Domain.Entities;
using AgriSustain.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace AgriSustain.Infrastructure.Repositories;

public sealed class OfftakeRepository(AgriSustainContext db, TimeProvider? clock = null)
    : IOfftakeRepository, IOfftakeTerminationRepository
{
    private static readonly string[] s_wholesaleOrderTypes = ["B2B", "Wholesale", "PreOrder"];

    public Task<B2bcontract?> ForTerminationAsync(long userId, long id, bool farmer, CancellationToken ct) =>
        db.B2bcontracts.Include(c => c.TerminationRequests)
            .Include(c => c.FarmerProfile).Include(c => c.WholesaleBuyerProfile)
            .Include(c => c.PaymentTransactions).ThenInclude(p => p.RefundTransactions).AsSplitQuery()
            .SingleOrDefaultAsync(c => c.B2bcontractId == id && (farmer
                ? c.FarmerProfile.UserId == userId && c.FarmerProfile.User.Status == "Active" && c.FarmerProfile.VerificationStatus == "Approved"
                : c.WholesaleBuyerProfile.UserId == userId && c.WholesaleBuyerProfile.User.Status == "Active"
                    && c.WholesaleBuyerProfile.VerificationStatus == "Approved"), ct);

    public Task<long?> ApprovedBuyerAsync(long userId, CancellationToken ct) =>
        db.WholesaleBuyerProfiles.Where(x => x.UserId == userId
            && x.User.Status == "Active" && x.VerificationStatus == "Approved")
            .Select(x => (long?)x.WholesaleBuyerProfileId).SingleOrDefaultAsync(ct);

    public async Task<IReadOnlyList<OfftakeProduct>> CatalogAsync(string? keyword, int page,
        CancellationToken ct)
    {
        var products = db.Products.AsNoTracking().Where(MarketplaceRules.PublicProduct).Where(p => p.WholesaleMinQuantity > 0);
        if (!string.IsNullOrWhiteSpace(keyword))
        {
            products = products.Where(x => x.ProductName.Contains(keyword));
        }
        const int pageSize = OfftakeCatalog.PageSize;
        const int batchSize = 100;
        var ordered = products.OrderBy(x => x.ProductName).ThenBy(x => x.ProductId);
        var skip = (page - 1) * pageSize;
        var matches = new List<OfftakeProduct>(pageSize + 1);
        for (var offset = 0; matches.Count <= pageSize; offset += batchSize)
        {
            var batch = await ProductsWithCapacityAsync(ordered.Skip(offset).Take(batchSize), ct);
            foreach (var product in batch.Where(p => p.AvailableQuantity >= p.MinimumQuantity))
            {
                if (skip > 0)
                    skip--;
                else
                    matches.Add(product);

                if (matches.Count > pageSize)
                    return matches;
            }
            if (batch.Count < batchSize)
                break;
        }
        return matches;
    }

    public async Task<OfftakeProduct?> FindProductAsync(long farmerId, long productId,
        CancellationToken ct) =>
        (await ProductsWithCapacityAsync(db.Products.AsNoTracking().Where(MarketplaceRules.PublicProduct).Where(p => p.WholesaleMinQuantity > 0)
            .Where(x => x.FarmerProfileId == farmerId && x.ProductId == productId), ct)).SingleOrDefault();

    public Task<B2bcontract?> FindSubmissionAsync(long buyerId, string code, CancellationToken ct) =>
        db.B2bcontracts.AsNoTracking().Include(x => x.ContractVersions)
            .SingleOrDefaultAsync(x => x.WholesaleBuyerProfileId == buyerId
                && x.ContractNumber == code, ct);

    public Task<B2bcontract?> FindManagedAsync(long buyerId, long contractId, CancellationToken ct) =>
        db.B2bcontracts.FromSqlInterpolated(
                $"SELECT * FROM dbo.B2BContract WITH (UPDLOCK,HOLDLOCK) WHERE B2BContractId={contractId}")
            .Include(x => x.FarmerProfile)
            .Include(x => x.WholesaleBuyerProfile)
            .Include(x => x.TerminationRequests)
            .Include(x => x.ContractVersions).ThenInclude(x => x.ContractSignatures)
            .Include(x => x.ContractVersions).ThenInclude(x => x.ContractLines)
            .Include(x => x.ContractVersions).ThenInclude(x => x.ContractMilestones).ThenInclude(m => m.Invoices)
            .Include(x => x.PaymentTransactions).ThenInclude(x => x.RefundTransactions)
            .Include(x => x.PaymentTransactions).ThenInclude(x => x.ContractDepositAllocations)
                .ThenInclude(x => x.PaymentInvoiceAllocations)
            .AsSplitQuery()
            .SingleOrDefaultAsync(x => x.WholesaleBuyerProfileId == buyerId
                && x.B2bcontractId == contractId, ct);

    public Task<bool> HasCommitmentsAsync(long contractId, CancellationToken ct, bool editingRevision = false) =>
        ContractsWithCommitments(editingRevision).AnyAsync(x => x.B2bcontractId == contractId, ct);

    public Task<bool> HasOpenDeliveryDisputeAsync(long contractId, long? exceptTicketId, CancellationToken ct) =>
        db.DisputeTickets.AnyAsync(t => t.B2bcontractId == contractId
            && t.DisputeReason == "ContractDeliveryDiscrepancy" && t.DisputeTicketId != exceptTicketId
            && t.TicketStatus != "Resolved" && t.TicketStatus != "Closed" && t.TicketStatus != "Rejected", ct);

    public Task<Shipment?> FindShipmentForInspectionAsync(long buyerId, long contractId, long shipmentId,
        CancellationToken ct) =>
        db.Shipments.Include(s => s.SellerOrder).ThenInclude(o => o.Order)
            .Include(s => s.SellerOrder).ThenInclude(o => o.Shipments)
            .Include(s => s.SellerOrder).ThenInclude(o => o.DisputeTickets).ThenInclude(t => t.DisputeEvidences)
            .Include(s => s.ShipmentItems).ThenInclude(i => i.OrderItemBatchAllocation).ThenInclude(a => a.HarvestBatch)
            .Include(s => s.ShipmentItems).ThenInclude(i => i.OrderItemBatchAllocation).ThenInclude(a => a.OrderItem)
            .Include(s => s.ContractMilestone).ThenInclude(m => m!.ContractVersion).ThenInclude(v => v.B2bcontract)
            .Include(s => s.ContractMilestone).ThenInclude(m => m!.ContractVersion).ThenInclude(v => v.ContractLines)
            .Include(s => s.ContractMilestone).ThenInclude(m => m!.Invoices).ThenInclude(i => i.InvoiceLines)
            .Include(s => s.ContractMilestone).ThenInclude(m => m!.Invoices).ThenInclude(i => i.PaymentInvoiceAllocations)
            .Include(s => s.ContractMilestone).ThenInclude(m => m!.ContractDepositAllocations).ThenInclude(a => a.PaymentTransaction)
            .Include(s => s.ContractMilestone).ThenInclude(m => m!.ContractDepositAllocations).ThenInclude(a => a.PaymentInvoiceAllocations)
            .Include(s => s.ContractMilestone).ThenInclude(m => m!.Shipments).ThenInclude(s => s.ShipmentItems)
                .ThenInclude(i => i.OrderItemBatchAllocation).ThenInclude(a => a.OrderItem)
            .AsSplitQuery().SingleOrDefaultAsync(s => s.ShipmentId == shipmentId
                && s.SellerOrder.B2bcontractId == contractId && s.ContractMilestone != null
                && s.ContractMilestone.B2bcontractId == contractId
                && s.ContractMilestone.ContractVersion.B2bcontract.WholesaleBuyerProfileId == buyerId
                && s.SellerOrder.Order.BuyerUserId == s.ContractMilestone.ContractVersion.B2bcontract.WholesaleBuyerProfile.UserId, ct);

    public Task<ContractMilestone?> FindMilestoneForSettlementAsync(long buyerId, long contractId, long milestoneId,
        CancellationToken ct) =>
        db.ContractMilestones
            .Include(m => m.ContractVersion).ThenInclude(v => v.B2bcontract).ThenInclude(c => c.FarmerProfile)
            .Include(m => m.ContractVersion).ThenInclude(v => v.ContractLines)
            .Include(m => m.ContractVersion).ThenInclude(v => v.ContractMilestones).ThenInclude(x => x.Shipments)
            .Include(m => m.Invoices).ThenInclude(i => i.InvoiceLines)
            .Include(m => m.Invoices).ThenInclude(i => i.PaymentInvoiceAllocations)
            .Include(m => m.ContractDepositAllocations).ThenInclude(a => a.PaymentTransaction)
                .ThenInclude(p => p.ContractDepositAllocations).ThenInclude(a => a.PaymentInvoiceAllocations)
            .Include(m => m.ContractDepositAllocations).ThenInclude(a => a.PaymentTransaction)
                .ThenInclude(p => p.RefundTransactions)
            .Include(m => m.ContractDepositAllocations).ThenInclude(a => a.PaymentInvoiceAllocations)
            .Include(m => m.Shipments).ThenInclude(s => s.ShipmentItems)
                .ThenInclude(i => i.OrderItemBatchAllocation).ThenInclude(a => a.OrderItem)
            .AsSplitQuery().SingleOrDefaultAsync(m => m.ContractMilestoneId == milestoneId
                && m.B2bcontractId == contractId
                && m.ContractVersion.B2bcontract.WholesaleBuyerProfileId == buyerId, ct);

    public Task<DisputeEvidence?> FindContractEvidenceAsync(long buyerUserId, long contractId, long evidenceId,
        CancellationToken ct) =>
        db.DisputeEvidences.AsNoTracking().Where(e => e.DisputeEvidenceId == evidenceId
            && (e.DisputeTicket.B2bcontractId == contractId || e.DisputeTicket.SellerOrder!.B2bcontractId == contractId)
            && Contracts(buyerUserId).Any(c => c.B2bcontractId == contractId)).SingleOrDefaultAsync(ct);

    internal static IQueryable<AuditLog> DeliveryProposalAudit(IQueryable<AuditLog> audits, long contractId) =>
        audits.Where(a => a.EntityType == "FarmerOfftakeContract" && a.EntityId == contractId
            && (a.Action == "Delay" || a.Action == OfftakeScheduleService.DecisionAction
                || a.Action == OfftakeDeliveryProposals.ShortageAction
                || a.Action == OfftakeContractRules.ShortageSettledAction));

    public async Task<IReadOnlyList<AuditLog>> DeliveryProposalHistoryAsync(long contractId, CancellationToken ct) =>
        await DeliveryProposalAudit(db.AuditLogs.AsNoTracking(), contractId)
            .OrderBy(x => x.AuditLogId).ToListAsync(ct);

    public Task<ContractTerminationRequest?> FindTerminationRequestAsync(long buyerUserId, long contractId,
        CancellationToken ct) =>
        db.ContractTerminationRequests.AsNoTracking()
            .Where(t => t.B2bcontractId == contractId && Contracts(buyerUserId).Any(c => c.B2bcontractId == contractId))
            .OrderByDescending(t => t.RequestedAt).ThenByDescending(t => t.ContractTerminationRequestId)
            .FirstOrDefaultAsync(ct);

    public async Task<IReadOnlyList<OfftakeDiscrepancyReply>> DiscrepancyRepliesAsync(long contractId,
        long ticketId, CancellationToken ct) => Replies(await db.AuditLogs.AsNoTracking()
            .Where(a => a.EntityType == "FarmerOfftakeContract" && a.EntityId == contractId && a.Action == "Discrepancy")
            .OrderByDescending(a => a.OccurredAt).ThenByDescending(a => a.AuditLogId).ToListAsync(ct), ticketId);

    public async Task<IReadOnlyList<long>> OfftakeReviewersAsync(CancellationToken ct) =>
        await db.Users.Where(u => u.Status == "Active" && u.Role == "CustomerSupport")
            .Select(u => u.UserId).ToListAsync(ct);

    public async Task<IReadOnlyList<long>> OfftakeFinanceUsersAsync(CancellationToken ct) =>
        await db.Users.Where(u => u.Status == "Active" && u.Role == "FinanceStaff")
            .Select(u => u.UserId).ToListAsync(ct);

    private IQueryable<B2bcontract> ContractsWithCommitments(bool editingRevision) =>
        db.B2bcontracts.Where(x => x.SignedDate != null || x.DigitalSignatureStatus == "FullySigned"
                || x.PaymentTransactions.Any() || x.SellerOrders.Any()
                || x.ContractMilestones.Any(m => m.DeliveredQuantity > 0 || m.PaidAmount > 0
                    || m.Invoices.Any() || m.Shipments.Any())
                || x.ContractVersions.Any(v => v.VersionStatus == "Signed"
                    || ((!editingRevision || v.ProposedByUserId != x.FarmerProfile.UserId)
                        && v.VersionStatus != "Rejected" && v.VersionStatus != "Superseded"
                        && v.VersionStatus != "Expired" && v.VersionStatus != "Withdrawn"
                        && v.ContractSignatures.Any(s => s.PartyRole == "Farmer"
                            && s.ConfirmationStatus == "Confirmed"))));

    public void Add(B2bcontract contract) => db.B2bcontracts.Add(contract);

    public Task<long> FarmerUserIdAsync(long farmerId, CancellationToken ct) =>
        db.FarmerProfiles.Where(x => x.FarmerProfileId == farmerId)
            .Select(x => x.UserId).SingleAsync(ct);

    public void AddNotification(Notification notification) => db.Notifications.Add(notification);

    public void AddAudit(AuditLog log) => db.AuditLogs.Add(log);

    public async Task<OfftakeTrackingPage> TrackAsync(long userId, bool orders,
        OfftakeTrackingQuery query, CancellationToken ct)
    {
        var statuses = orders ? Orders(userId).Select(x => x.OrderStatus)
            : Contracts(userId).Select(x => x.Status);
        var counts = await statuses.GroupBy(x => x)
            .Select(x => new OfftakeStatusCount(x.Key, x.Count())).ToListAsync(ct);
        var keyword = query.Keyword?.Trim();
        var product = query.Product?.Trim();
        var rows = orders ? OrderRows(userId, keyword, product)
            : ContractRows(userId, keyword, product);
        if (!string.IsNullOrWhiteSpace(query.Status))
        {
            rows = rows.Where(x => x.Status == query.Status);
        }
        if (query.From is DateOnly from)
        {
            var start = from.ToDateTime(TimeOnly.MinValue).AddHours(-7);
            rows = rows.Where(x => x.CreatedAt >= start);
        }
        if (query.To is DateOnly to)
        {
            var end = to.AddDays(1).ToDateTime(TimeOnly.MinValue).AddHours(-7);
            rows = rows.Where(x => x.CreatedAt < end);
        }

        var total = await rows.CountAsync(ct);
        var page = Math.Min(query.Page, Math.Max(1, (total - 1) / query.PageSize + 1));
        var items = await rows.OrderByDescending(x => x.CreatedAt).ThenByDescending(x => x.Id)
            .Skip((page - 1) * query.PageSize).Take(query.PageSize).ToListAsync(ct);
        return new(items, total, page, query.PageSize, counts);
    }

    public Task<OfftakeTrackingDetail?> DetailAsync(long userId, bool orders, long id,
        CancellationToken ct) => orders ? OrderDetailAsync(userId, id, ct)
            : ContractDetailAsync(Contracts(userId), userId, id, false, ct);

    public Task<OfftakeTrackingDetail?> FarmerDetailAsync(long userId, long id,
        CancellationToken ct) =>
        ContractDetailAsync(db.B2bcontracts.AsNoTracking().Where(x =>
            x.FarmerProfile.UserId == userId && x.Status != "Draft"
            && x.ContractVersions.Any(v => v.ContractSignatures.Any(s =>
                s.SignedByUserId == x.WholesaleBuyerProfile.UserId
                && s.ConfirmationStatus == "Confirmed"))), userId, id, true, ct);

    private async Task<OfftakeTrackingDetail?> ContractDetailAsync(IQueryable<B2bcontract> contracts,
        long userId, long id, bool forFarmer, CancellationToken ct)
    {
        var details = contracts.Where(x => x.B2bcontractId == id).Include(c => c.TerminationRequests)
            .Include(x => x.FarmerProfile)
            .Include(x => x.WholesaleBuyerProfile)
            .Include(x => x.TerminationRequests)
            .Include(x => x.ContractVersions).ThenInclude(x => x.ContractSignatures)
                .ThenInclude(x => x.SignedByUser)
            .Include(x => x.ContractLines).ThenInclude(x => x.Product)
            .Include(x => x.ContractMilestones).ThenInclude(x => x.Invoices).AsSplitQuery();
        if (!forFarmer)
        {
            details = details.Include(x => x.SellerOrders.Where(o => o.Order.BuyerUserId == userId))
                .ThenInclude(x => x.Invoices)
                .Include(x => x.SellerOrders.Where(o => o.Order.BuyerUserId == userId))
                .ThenInclude(x => x.Shipments).ThenInclude(s => s.ShipmentItems)
                .ThenInclude(i => i.OrderItemBatchAllocation).ThenInclude(a => a.HarvestBatch)
                .Include(x => x.SellerOrders.Where(o => o.Order.BuyerUserId == userId))
                .ThenInclude(x => x.Shipments).ThenInclude(s => s.ContractMilestone)
                .Include(x => x.SellerOrders.Where(o => o.Order.BuyerUserId == userId))
                .ThenInclude(x => x.Shipments).ThenInclude(s => s.ShipmentItems)
                .ThenInclude(i => i.OrderItemBatchAllocation).ThenInclude(a => a.OrderItem);
        }
        var contract = await details.SingleOrDefaultAsync(ct);
        if (contract is null)
        {
            return null;
        }

        var version = contract.ContractVersions
            .SingleOrDefault(x => x.VersionNo == contract.CurrentVersionNo);
        var versionLines = contract.ContractLines.Where(x => version is null
            || x.ContractVersionId == version.ContractVersionId).ToList();
        var displayUnit = versionLines.Count == 1 ? RequestedUnit(version, versionLines[0]) : null;
        var lines = versionLines
            .Select(x => new OfftakeLine(x.Product.ProductName, x.CommittedQuantity,
                x.UnitSnapshot, x.AgreedPrice, x.PriceFormula, x.QualitySpecification,
                displayUnit is null ? null : x.CommittedQuantity / displayUnit.Factor,
                displayUnit?.Unit)).ToList();
        var orderedMilestones = contract.ContractMilestones.OrderBy(x => x.DueDate).ToList();
        var history = forFarmer ? [] : await db.AuditLogs.AsNoTracking()
            .Where(a => a.EntityType == "FarmerOfftakeContract" && a.EntityId == id
                && (a.Action == "Reject" || a.Action == "Delay"
                    || a.Action == "Discrepancy" || a.Action == "Review"
                    || a.Action == OfftakeDisputeService.MessageAction || a.Action == OfftakeDisputeConversation.ReferralAction
                    || a.Action == OfftakeDisputeConversation.DecisionAction
                    || a.Action == OfftakeScheduleService.DecisionAction
                    || a.Action == OfftakeDeliveryProposals.ShortageAction
                    || a.Action == OfftakeContractRules.ShortageSettledAction
                    || a.Action == OfftakeContractRules.OverdueInvoiceSupportAction))
            .OrderByDescending(a => a.OccurredAt).ThenByDescending(a => a.AuditLogId).ToListAsync(ct);
        var proposals = forFarmer ? [] : OfftakeDeliveryProposals.Read(history);
        var relatedTickets = forFarmer ? [] : await db.DisputeTickets.AsNoTracking().Where(t =>
                t.DisputeReason == "ContractDeliveryDiscrepancy"
                && t.B2bcontractId == id && t.SellerOrder!.Order.BuyerUserId == userId)
            .Include(t => t.DisputeEvidences)
            .Include(t => t.DisputeEvidenceRequests)
            .OrderByDescending(t => t.CreatedAt).ToListAsync(ct);
        var hasOpenDispute = relatedTickets.Any(OfftakeContractRules.OpenDispute);
        var milestones = orderedMilestones.Where(x => x.DeliveryQuantity != null && (version is null
                || x.ContractVersionId == version.ContractVersionId
                || x.DeliveredQuantity > 0 || x.Invoices.Count > 0))
            .Select(x =>
            {
                var settled = !forFarmer && OfftakeContractRules.IsShortageSettled(x, history);
                var shipments = contract.SellerOrders.SelectMany(o => o.Shipments)
                    .Where(s => s.ContractMilestoneId == x.ContractMilestoneId).ToList();
                var pendingInspection = shipments.Any(s => !s.ReceivedAt.HasValue || s.ShipmentItems.Any(i =>
                    i.ReconciliationStatus is not ("Accepted" or "Resolved")));
                var approved = OfftakeDeliveryProposals.ApprovedFor(proposals, x.ContractMilestoneId);
                var canSettleShortage = !forFarmer && contract.Status == "Active"
                    && version != null && x.ContractVersionId == version.ContractVersionId
                    && x.MilestoneType == "DeliveryAndPayment" && x.DeliveryQuantity > 0
                    && x.FulfillmentStatus != "Delivered"
                    && x.AcceptedQuantity > 0 && x.AcceptedQuantity < x.DeliveryQuantity.Value
                    && !hasOpenDispute && !pendingInspection
                    && approved is not null && approved.Quantity == x.AcceptedQuantity;
                return Delivery(x, canSettleShortage, settled) with { ShortageProposalId = approved?.Id };
            }).ToList();
        var invoices = contract.ContractMilestones.SelectMany(x => x.Invoices)
            .Concat(contract.SellerOrders.SelectMany(x => x.Invoices));
        var confirmationProposal = contract.Status == "Active"
            ? contract.ContractVersions.Where(v => v.VersionNo > contract.CurrentVersionNo
                && v.VersionStatus == "Pending").OrderByDescending(v => v.VersionNo).FirstOrDefault()
            : version;
        var canConfirm = !forFarmer && contract.Status is ("Negotiating" or "Active")
            && confirmationProposal?.FarmerProposedDeposit != null
            && confirmationProposal.DepositReturnReason == null
            && !OfftakeContractRules.Expired(confirmationProposal, DateTime.UtcNow)
            && confirmationProposal.VersionStatus == "Pending"
            && confirmationProposal.ContractSignatures.Any(s => s.PartyRole == "Farmer"
                && OfftakeContractRules.Confirmed(s));
        var goodsValue = OfftakeContractRules.GoodsValue(versionLines);
        var confirmationGoods = confirmationProposal is null ? 0 : OfftakeContractRules.GoodsValue(
            contract.ContractLines.Where(l => l.ContractVersionId == confirmationProposal.ContractVersionId));
        var confirmations = version?.ContractSignatures.Select(x => new OfftakeConfirmation(
            x.PartyRole, x.ConfirmedAt, x.ConfirmationStatus,
            x.ConfirmationStatus == "Confirmed" && x.ConfirmedAt.HasValue
                ? x.SignedByUser?.FullName : null)).ToList() ?? [];
        var partner = forFarmer ? contract.WholesaleBuyerProfile.CompanyName
            : contract.FarmerProfile.FarmName;
        var farmer = contract.FarmerProfile;
        var buyer = contract.WholesaleBuyerProfile;
        var (terms, proposedChanges) = version is null ? (null, null)
            : OfftakeContractRules.SplitAmendment(version.TermsAndConditions);
        var depositDue = orderedMilestones.FirstOrDefault(m => m.ContractVersionId == version?.ContractVersionId
            && ContractPaymentRules.IsDeposit(m.MilestoneType))?.DueDate;
        decimal? DepositFor(ContractVersion candidate) =>
            candidate.VersionStatus == "Signed"
                ? orderedMilestones.FirstOrDefault(m => m.ContractVersionId == candidate.ContractVersionId
                    && ContractPaymentRules.IsDeposit(m.MilestoneType))?.Amount
                    ?? candidate.FarmerProposedDeposit
                    ?? (candidate.VersionNo == contract.CurrentVersionNo ? contract.DepositAmount : null)
                : candidate.FarmerProposedDeposit;
        var versionDeposit = version is null ? null : DepositFor(version);
        var termsRejections = OfftakeService.TermsRejectionCount(contract);
        // The latest rejection has not yet consumed its resubmission.
        var resubmissionsUsed = Math.Max(0, termsRejections - (contract.Status is "Rejected" or "Closed" ? 1 : 0));
        var detailNow = (clock ?? TimeProvider.System).GetUtcNow().UtcDateTime;
        return new(contract.ContractNumber, contract.Status, partner,
            version?.VersionNo, terms, contract.PaymentTerms,
            forFarmer ? contract.DepositAmount : versionDeposit, contract.ValidFrom, contract.ValidUntil, lines, milestones,
            Shipments(contract.SellerOrders, version, contract.Status is "Active" or "Terminated", contract.ValidUntil, detailNow),
            Invoices(invoices, contract, detailNow, history), confirmations)
        {
            Termination = TerminationView.From(contract.ContractTerminationRequest, userId, forBuyer: !forFarmer),
            DepositDue = depositDue,
            DepositOverdue = !forFarmer && contract.Status == "Cancelled"
                && history.Any(a => a.Action == "DepositOverdue"),
            RejectedAt = contract.Status is "Rejected" or "Closed" && history.FirstOrDefault(a => a.Action == "Reject") is { } rejection
                ? DateTime.SpecifyKind(rejection.OccurredAt, DateTimeKind.Utc) : null,
            Versions = contract.ContractVersions.OrderByDescending(v => v.VersionNo).Select(v =>
                new OfftakeVersionSummary(v.VersionNo, DateTime.SpecifyKind(v.CreatedAt, DateTimeKind.Utc), v.VersionNo == contract.CurrentVersionNo && contract.Status == "Expired" ? "Expired"
                    : !forFarmer && v.VersionStatus == "Pending" && v.DepositReturnReason != null ? "Rejected" : v.VersionStatus,
                !forFarmer && v.DepositReturnReason != null && v.DepositRevisionReason != null
                    ? $"Nông dân phản hồi cọc: {v.DepositRevisionReason} · Đề nghị xem lại: {v.DepositReturnReason}"
                    : !forFarmer && v.DepositReturnReason != null
                        ? v.DepositReturnReason
                        : v.DepositRevisionReason ?? v.FeedbackReason)
                 {
                     Deposit = forFarmer ? null : DepositFor(v)
                 }).ToList(),
             RemainingResubmissions = forFarmer ? null : Math.Max(0, 3 - resubmissionsUsed),
             AwaitingTermsParty = forFarmer || version is not { VersionStatus: "Pending" }
                 || !OfftakeContractRules.AwaitingResponse(contract.Status)
                 || OfftakeContractRules.Expired(version, DateTime.UtcNow) ? null
                 : canConfirm || (version.ProposedByUserId == farmer.UserId && version.DepositReturnReason == null)
                     ? "WholesaleBuyer" : "Farmer",
             DepositWindowDays = forFarmer || version is null ? null
                 : OfftakeService.ReadSnapshot(canConfirm ? confirmationProposal : version)?.DepositDays ?? 3,
            Production = forFarmer ? [] : await ProductionAsync(versionLines, ct),
            DeliveryEvents = history.Where(a => a.Action is "Delay" or OfftakeDeliveryProposals.ShortageAction).Select(a =>
            {
                var input = ReadAction<ContractDelayRequest>(a);
                var isShortage = a.Action == OfftakeDeliveryProposals.ShortageAction
                    || string.Equals(input?.Kind, OfftakeScheduleService.Shortage, StringComparison.OrdinalIgnoreCase);
                var proposedDate = !isShortage && input?.ProposedDate is DateOnly d && d != default ? d : (DateOnly?)null;
                return new OfftakeContractEvent(
                    isShortage ? OfftakeDeliveryProposals.ShortageAction : a.Action,
                    a.OccurredAt, a.Reason, proposedDate, input?.Quantity);
            }).ToList(),
            Discrepancies = relatedTickets.Select(t =>
            {
                var replies = Replies(history, t.DisputeTicketId);
                var messages = OfftakeDisputeConversation.Entries(history, t, farmer.UserId, buyer.UserId)
                    .Select(x => new OfftakeDisputeMessage(x.Party == "WholesaleBuyer", x.At, x.Note, x.Files)
                    {
                        Quantity = x.Quantity, EvidenceIds = x.EvidenceIds, Kind = x.Kind,
                    }).ToList();
                var now = (clock ?? TimeProvider.System).GetUtcNow().UtcDateTime;
                var status = OfftakeDisputeService.PartyDisplayStatus(t, now);
                var due = OfftakeDisputeService.PartyReplyDeadline(t, now);
                var awaiting = OfftakeDisputeService.WaitingParty(t, farmer.UserId, now);
                return new OfftakeDiscrepancy(t.DisputeTicketId, t.SellerOrderId,
                    t.TicketStatus, t.Description, t.ResolutionNotes, replies,
                    t.DisputeEvidences.OrderBy(e => e.SubmittedAt).Select(e => new OfftakeEvidence(
                        string.IsNullOrEmpty(e.FileUrl) ? 0 : e.DisputeEvidenceId, e.SubmittedByUserId == userId,
                        e.Description, DateTime.SpecifyKind(e.SubmittedAt, DateTimeKind.Utc))).ToList())
                {
                    DisplayStatus = status,
                    ShipmentId = t.ShipmentId ?? (contract.SellerOrders.SingleOrDefault(o => o.SellerOrderId == t.SellerOrderId)
                        ?.Shipments is { Count: 1 } shipments ? shipments.Single().ShipmentId : null),
                    CreatedAt = DateTime.SpecifyKind(t.CreatedAt, DateTimeKind.Utc),
                    ResponseDueAt = due,
                    BilateralResponseExpired = OfftakeDisputeService.BilateralResponseExpired(t, now),
                    AwaitingParty = awaiting,
                    Messages = messages,
                    Referred = t.SupportReferredAt.HasValue,
                    Finding = t.SupportReferredAt.HasValue ? t.FaultParty : null,
                    Decision = status == "Resolved" ? OfftakeDisputeConversation.Decision(history, t) : null,
                    Requests = t.DisputeEvidenceRequests.OrderBy(r => r.RequestedAt).ThenBy(r => r.EvidenceRequestId)
                        .Select(r => new OfftakeDisputeRequest(r.EvidenceRequestId,
                        r.RequestedPartyUserId == farmer.UserId ? "Farmer" : "WholesaleBuyer", r.Instructions,
                        DateTime.SpecifyKind(r.RequestedAt, DateTimeKind.Utc),
                        r.ResponseDeadline,
                        OfftakeDisputeConversation.RequestStatus(r, now))).ToList(),
                };
            }).ToList(),
            FeedbackReason = version?.FeedbackReason,
            DepositRevisionReason = forFarmer ? null : version?.DepositRevisionReason,
            ConfirmationDepositReason = canConfirm
                ? confirmationProposal!.DepositRevisionReason ?? confirmationProposal.FeedbackReason
                : null,
            ProposedChanges = contract.Status == "Rejected" ? null
                : confirmationProposal != null && confirmationProposal != version
                    ? OfftakeContractRules.SplitAmendment(confirmationProposal.TermsAndConditions).Changes
                    : proposedChanges,
            CanConfirmFarmerDeposit = canConfirm,
            ConfirmationVersion = canConfirm ? confirmationProposal!.VersionNo : null,
            ConfirmationDeposit = canConfirm ? confirmationProposal!.FarmerProposedDeposit : null,
            ConfirmationGoodsValue = canConfirm ? confirmationGoods : null,
            ConfirmationDepositRate = canConfirm
                ? OfftakeContractRules.DepositRate(confirmationProposal!.FarmerProposedDeposit, confirmationGoods) : null,
            GoodsValue = forFarmer ? null : goodsValue,
            DepositRate = forFarmer ? null : OfftakeContractRules.DepositRate(versionDeposit, goodsValue),
            ConfirmationDueAtUtc = canConfirm && confirmationProposal!.ResponseDueAtUtc is { } confirmationDeadline
                ? DateTime.SpecifyKind(confirmationDeadline, DateTimeKind.Utc) : null,
            ResponseDueAtUtc = version?.ResponseDueAtUtc is { } responseDeadline
                ? DateTime.SpecifyKind(responseDeadline, DateTimeKind.Utc) : null,
            DepositConfirmed = contract.DepositAmount > 0 && orderedMilestones.Any(m =>
                m.ContractVersionId == version?.ContractVersionId && ContractPaymentRules.IsDeposit(m.MilestoneType)
                && m.PaidAmount >= contract.DepositAmount),
            CanEditRevision = !forFarmer && (contract.Status == "Rejected" && version?.VersionStatus == "Rejected"
                    && termsRejections <= 3
                || contract.Status is ("Negotiating" or "UnderNegotiation") && version is { VersionStatus: "Pending" }
                    && version.ProposedByUserId == farmer.UserId
                    && (version.FarmerProposedDeposit == null || version.FeedbackReason != null)
                    && !OfftakeContractRules.Expired(version, DateTime.UtcNow)
                    && !confirmations.Any(x => (x.Role is "WholesaleBuyer" or "Buyer") && x.Status == "Confirmed"))
                && !await HasCommitmentsAsync(id, ct, editingRevision: true),
            CanWithdraw = !forFarmer && !OfftakeTermination.IsOpen(contract.ContractTerminationRequest)
                && (contract.Status is "Draft" or "AwaitingDeposit" || OfftakeContractRules.AwaitingResponse(contract.Status)),
            Document = forFarmer ? null : new(
                new(farmer.FarmName, farmer.RepresentativeName, farmer.Address, null),
                new(buyer.CompanyName, buyer.RepresentativeName, buyer.BusinessAddress, buyer.TaxCode),
                orderedMilestones.Where(x => x.ContractVersionId == version?.ContractVersionId
                    && x.DeliveryQuantity > 0).Select(x => Delivery(x)).ToList(),
                version?.CreatedAt ?? contract.CreatedAt)
        };
    }

    private static List<OfftakeDiscrepancyReply> Replies(IEnumerable<AuditLog> history, long ticketId) =>
        history.Where(a => a.Action == "Discrepancy").Select(a => (Log: a, Input: ReadAction<ContractDiscrepancyResponseRequest>(a)))
            .Where(x => x.Input?.TicketId == ticketId)
            .Select(x => new OfftakeDiscrepancyReply(x.Input!.ShipmentItemId, x.Input.ProposedQuantity,
                x.Input.ProposedResolution, x.Log.Reason, DateTime.SpecifyKind(x.Log.OccurredAt, DateTimeKind.Utc))).ToList();

    private async Task<IReadOnlyList<OfftakeSeasonProgress>> ProductionAsync(List<ContractLine> lines, CancellationToken ct)
    {
        var seasonIds = lines.Where(l => l.CropSeasonId.HasValue).Select(l => l.CropSeasonId!.Value).Distinct().ToArray();
        if (seasonIds.Length == 0) return [];
        var seasons = await db.CropSeasons.AsNoTracking().Where(s => seasonIds.Contains(s.CropSeasonId))
            .Include(s => s.Product).Include(s => s.HarvestBatches)
            .Include(s => s.CultivationLogs.OrderByDescending(l => l.ActionDate)
                .ThenByDescending(l => l.CultivationLogId).Take(5)).AsSplitQuery().ToListAsync(ct);
        var today = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(7));
        return seasons.Select(s => new OfftakeSeasonProgress(s.Product.ProductName, s.SeasonName, s.Status,
            s.EstimatedHarvestDate, s.ActualHarvestDate,
            s.HarvestBatches.Where(b => b.ActualHarvestDate.HasValue).Sum(b => b.HarvestYield), s.YieldUnit,
            s.ActualHarvestDate is null && s.EstimatedHarvestDate < today
                && s.Status is not ("Cancelled" or "Crop Failure" or "Completed"),
            s.CultivationLogs.OrderByDescending(l => l.ActionDate).Select(l =>
                new OfftakeProductionLog(l.ActionDate, l.ActionType, l.DetailDescription)).ToList())).ToList();
    }

    private static T? ReadAction<T>(AuditLog log)
    {
        if (log.NewValue is null) return default;
        try
        {
            using var json = JsonDocument.Parse(log.NewValue);
            return json.RootElement.ValueKind == JsonValueKind.Object && json.RootElement.TryGetProperty("Input", out var input)
                ? input.Deserialize<T>() : default;
        }
        catch (JsonException)
        {
            return default;
        }
    }

    private static OfftakeDelivery Delivery(ContractMilestone milestone, bool canSettleShortage = false, bool shortageSettled = false) =>
        new(milestone.MilestoneTitle, milestone.DueDate, milestone.DeliveryQuantity,
            milestone.DeliveredQuantity, milestone.AcceptedQuantity,
            milestone.FulfillmentStatus, milestone.PaymentStatus)
        {
            Id = milestone.ContractMilestoneId,
            CanSettleShortage = canSettleShortage,
            ShortageSettled = shortageSettled,
        };

    private static OfftakeQuantityUnit? RequestedUnit(ContractVersion? version, ContractLine line)
    {
        var snapshot = version?.LineSnapshotJson;
        if (string.IsNullOrWhiteSpace(snapshot))
            return null;
        try
        {
            using var document = JsonDocument.Parse(snapshot);
            if (document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty(nameof(OfftakeProposalRequest.QuantityUnit), out var value)
                && value.ValueKind == JsonValueKind.String)
            {
                return OfftakeQuantityUnit.For(line.UnitSnapshot)
                    .FirstOrDefault(unit => unit.Unit == value.GetString());
            }
        }
        catch (JsonException)
        {
            return null;
        }
        return null;
    }

    private async Task<OfftakeTrackingDetail?> OrderDetailAsync(long userId, long id,
        CancellationToken ct)
    {
        var order = await Orders(userId).Where(x => x.OrderId == id)
            .Include(x => x.SellerOrders).ThenInclude(x => x.FarmerProfile)
            .Include(x => x.SellerOrders).ThenInclude(x => x.OrderItems).ThenInclude(x => x.Product)
            .Include(x => x.SellerOrders).ThenInclude(x => x.Shipments)
            .Include(x => x.SellerOrders).ThenInclude(x => x.Invoices)
            .AsSplitQuery().SingleOrDefaultAsync(ct);
        if (order is null)
        {
            return null;
        }

        var lines = order.SellerOrders.SelectMany(x => x.OrderItems).Select(x =>
            new OfftakeLine(x.ProductNameSnapshot ?? x.Product.ProductName, x.Quantity,
                x.UnitSnapshot, x.UnitPriceSnapshot, null)).ToList();
        var partner = string.Join(", ", order.SellerOrders.Select(x =>
            x.SellerNameSnapshot ?? x.FarmerProfile.FarmName).Distinct());
        return new(order.OrderCode, order.OrderStatus, partner, null, null, null, null, null,
            null, lines, [], Shipments(order.SellerOrders),
            Invoices(order.SellerOrders.SelectMany(x => x.Invoices)), []);
    }

    private IQueryable<B2bcontract> Contracts(long userId) =>
        db.B2bcontracts.AsNoTracking().Where(x => x.WholesaleBuyerProfile.UserId == userId);

    private IQueryable<Order> Orders(long userId) =>
        db.Orders.AsNoTracking().Where(x => x.BuyerUserId == userId
            && s_wholesaleOrderTypes.Contains(x.OrderType));

    private IQueryable<OfftakeTrackingRow> ContractRows(long userId, string? keyword,
        string? product)
    {
        var committed = ContractsWithCommitments(editingRevision: true);
        return from contract in Contracts(userId)
        where string.IsNullOrEmpty(keyword) || contract.ContractNumber.Contains(keyword)
            || contract.FarmerProfile.FarmName.Contains(keyword)
        let lines = contract.ContractLines.Where(x =>
            x.ContractVersion.VersionNo == contract.CurrentVersionNo || !contract.ContractVersions.Any())
        let matchingLines = lines.Where(x =>
            string.IsNullOrEmpty(product) || x.Product.ProductName.Contains(product))
        where string.IsNullOrEmpty(product) || matchingLines.Any()
        let first = matchingLines.OrderBy(x => x.ContractLineId).FirstOrDefault()
        let milestones = contract.ContractMilestones.Where(x => x.DeliveryQuantity != null
            && (x.ContractVersion.VersionNo == contract.CurrentVersionNo || !contract.ContractVersions.Any()))
        select new OfftakeTrackingRow
        {
            Id = contract.B2bcontractId, Code = contract.ContractNumber,
            Partner = contract.FarmerProfile.FarmName,
            Product = first == null ? null : first.Product.ProductName,
            ImageUrl = first == null ? null : first.Product.ProductImages.OrderByDescending(x => x.IsPrimary)
                .ThenBy(x => x.DisplayOrder).ThenBy(x => x.ProductImageId)
                .Select(x => x.ImageUrl).FirstOrDefault(),
            Quantity = first == null ? null : first.CommittedQuantity,
            Unit = first == null ? null : first.UnitSnapshot,
            Value = lines.Any() && !lines.Any(x => x.AgreedPrice == null)
                ? lines.Sum(x => x.CommittedQuantity * x.AgreedPrice) : null,
            CreatedAt = contract.CreatedAt, DeliveryFrom = milestones.Min(x => (DateOnly?)x.DueDate),
            DeliveryTo = milestones.Max(x => (DateOnly?)x.DueDate), Status = contract.Status,
            CanEditRevision = (contract.Status == "Rejected"
                    && contract.ContractVersions.Count(v => v.VersionStatus == "Rejected"
                        && v.DepositReturnReason == null && !string.IsNullOrWhiteSpace(v.FeedbackReason)) <= 3)
                || ((contract.Status == "Negotiating" || contract.Status == "UnderNegotiation")
                && contract.ContractVersions.Any(v => v.VersionNo == contract.CurrentVersionNo
                    && v.ProposedByUserId == contract.FarmerProfile.UserId
                    && v.VersionStatus == "Pending" && (v.FarmerProposedDeposit == null || v.FeedbackReason != null)
                    && (v.ResponseDueAtUtc == null || v.ResponseDueAtUtc > DateTime.UtcNow)
                    && !v.ContractSignatures.Any(s =>
                        (s.PartyRole == "WholesaleBuyer" || s.PartyRole == "Buyer")
                        && s.ConfirmationStatus == "Confirmed"))
                && !committed.Any(x => x.B2bcontractId == contract.B2bcontractId))
        };
    }

    private IQueryable<OfftakeTrackingRow> OrderRows(long userId, string? keyword, string? product) =>
        from order in Orders(userId)
        where string.IsNullOrEmpty(keyword) || order.OrderCode.Contains(keyword)
            || order.SellerOrders.Any(x =>
                (x.SellerNameSnapshot ?? x.FarmerProfile.FarmName).Contains(keyword))
        let seller = order.SellerOrders.OrderBy(x => x.SellerOrderId).FirstOrDefault()
        let matchingItems = order.SellerOrders.SelectMany(x => x.OrderItems)
            .Where(x => string.IsNullOrEmpty(product)
                || (x.ProductNameSnapshot ?? x.Product.ProductName).Contains(product))
        where string.IsNullOrEmpty(product) || matchingItems.Any()
        let first = matchingItems.OrderBy(x => x.OrderItemId).FirstOrDefault()
        select new OfftakeTrackingRow
        {
            Id = order.OrderId, Code = order.OrderCode,
            Partner = seller == null ? null : seller.SellerNameSnapshot ?? seller.FarmerProfile.FarmName,
            Product = first == null ? null : first.ProductNameSnapshot ?? first.Product.ProductName,
            ImageUrl = first == null ? null : first.Product.ProductImages.OrderByDescending(x => x.IsPrimary)
                .ThenBy(x => x.DisplayOrder).ThenBy(x => x.ProductImageId)
                .Select(x => x.ImageUrl).FirstOrDefault(),
            Quantity = first == null ? null : first.Quantity,
            Unit = first == null ? null : first.UnitSnapshot,
            Value = order.FinalAmount, CreatedAt = order.OrderDate,
            DeliveryFrom = order.ExpectedDeliveryDate.HasValue
                ? DateOnly.FromDateTime(order.ExpectedDeliveryDate.Value) : null,
            Status = order.OrderStatus
        };

    internal static IQueryable<ContractLine> CapacityCommitments(IQueryable<ContractLine> lines, DateTime now) =>
        lines.Where(line => line.ContractVersion.VersionNo == line.B2bcontract.CurrentVersionNo
            && (line.B2bcontract.Status == "Active" || line.B2bcontract.Status == "AwaitingDeposit"
                || line.B2bcontract.Status == "Completed" || line.B2bcontract.Status == "Terminated"
                || ((line.B2bcontract.Status == "PendingApproval" || line.B2bcontract.Status == "Negotiating"
                    || line.B2bcontract.Status == "UnderNegotiation" || line.B2bcontract.Status == "Proposed"
                    || line.B2bcontract.Status == "PendingConfirmation" || line.B2bcontract.Status == "Pending")
                    && line.ContractVersion.VersionStatus == "Pending"
                    && (line.ContractVersion.ResponseDueAtUtc == null || line.ContractVersion.ResponseDueAtUtc > now)
                    && line.ContractVersion.ContractSignatures.Any(s =>
                        s.PartyRole == "Farmer" && s.ConfirmationStatus == "Confirmed"))));

    private async Task<List<OfftakeProduct>> ProductsWithCapacityAsync(IQueryable<Product> query, CancellationToken ct)
    {
        var products = await ProductOptions(query).ToListAsync(ct);
        if (products.Count == 0) return [];
        var ids = products.Select(p => p.Id).ToArray();
        var seasons = await db.CropSeasons.AsNoTracking().Where(s => ids.Contains(s.ProductId)
            && s.FarmerProfileId == s.Product.FarmerProfileId
            && (s.Status == "Planned" || s.Status == "Planning" || s.Status == "Planting"
                || s.Status == "Growing" || s.Status == "Harvesting"))
            .ToListAsync(ct);
        var seasonIds = seasons.Select(s => s.CropSeasonId).ToArray();
        var now = (clock ?? TimeProvider.System).GetUtcNow().UtcDateTime;
        var commitments = (await CapacityCommitments(db.ContractLines.AsNoTracking()
                .Where(l => l.CropSeasonId.HasValue && seasonIds.Contains(l.CropSeasonId.Value)), now)
            .Include(l => l.B2bcontract).Include(l => l.ContractMilestones).ToListAsync(ct))
            .ToLookup(l => l.CropSeasonId);
        var campaigns = (await db.PreOrderCampaigns.AsNoTracking()
            .Where(c => seasonIds.Contains(c.CropSeasonId))
            .Include(c => c.Product).Include(c => c.PreOrderReservations).ToListAsync(ct))
            .ToLookup(c => c.CropSeasonId);
        var byProduct = seasons.ToLookup(s => s.ProductId);
        return products.Select(product =>
        {
            var capacity = byProduct[product.Id].Select(season =>
            {
                var remaining = SeasonCapacity.NewCommitments(season, commitments[season.CropSeasonId],
                    campaigns[season.CropSeasonId], null, now);
                var available = remaining.HasValue && OfftakeContractRules.TryConvertQuantity(
                    remaining.Value, season.YieldUnit, product.Unit, out var converted) ? converted : 0;
                return new OfftakeSeasonCapacity(season.EstimatedHarvestDate, available);
            }).ToArray();
            return product with
            {
                AvailableQuantity = capacity.Select(s => s.AvailableQuantity).DefaultIfEmpty().Max(),
                LatestHarvest = capacity.Select(s => (DateOnly?)s.Harvest).Max(),
                EligibleSeasons = capacity
            };
        }).ToList();
    }

    private static IQueryable<OfftakeProduct> ProductOptions(IQueryable<Product> products) =>
        products.Select(x => new OfftakeProduct(x.ProductId, x.FarmerProfileId,
            x.FarmerProfile.FarmName, x.ProductName, x.Category.CategoryName, x.Unit,
            x.ProductImages.OrderByDescending(i => i.IsPrimary).ThenBy(i => i.DisplayOrder)
                .ThenBy(i => i.ProductImageId).Select(i => i.ImageUrl).FirstOrDefault()) { MinimumQuantity = x.WholesaleMinQuantity!.Value });

    private static List<OfftakeInvoice> Invoices(
        IEnumerable<Invoice> invoices,
        B2bcontract? contract = null,
        DateTime? nowUtc = null,
        IEnumerable<AuditLog>? history = null)
    {
        var now = nowUtc ?? DateTime.UtcNow;
        var supportRequestedIds = history is null
            ? []
            : history.Where(a => a.Action == OfftakeContractRules.OverdueInvoiceSupportAction)
                .Select(a => OfftakeContractRules.ReadInvoiceId(a.NewValue))
                .OfType<long>()
                .ToHashSet();
        return invoices.DistinctBy(x => x.InvoiceId).OrderBy(x => x.IssuedAt)
            .Select(x =>
            {
                var unpaidFinal = OfftakeContractRules.IsUnpaidFinalInvoice(x)
                    && x.ContractMilestone is { } ms && ms.Amount > ms.PaidAmount;
                DateTime? overdueAt = x.InvoiceNumber.StartsWith("OFT-INV-", StringComparison.Ordinal)
                    ? OfftakeContractRules.EffectiveInvoiceDeadline(x, x.ContractMilestone?.DueDate)
                    : OfftakeContractRules.InvoiceOverdueAtUtc(x.DueAt, x.ContractMilestone?.DueDate);
                var isOverdue = unpaidFinal && overdueAt is DateTime od && od <= now;
                var reminderElapsed = unpaidFinal && overdueAt is DateTime od2
                    && od2.Add(OfftakeContractRules.InvoiceOverdueReminderWindow) <= now;
                return new OfftakeInvoice(x.InvoiceNumber, x.IssuedAt,
                    x.InvoiceNumber.StartsWith("OFT-INV-", StringComparison.Ordinal) ? overdueAt : x.DueAt, x.TotalAmount, x.InvoiceStatus)
                {
                    Id = x.InvoiceId,
                    MilestoneId = x.ContractMilestoneId,
                    CanPay = (contract?.Status is "Active" or "Terminated") && x.InvoiceNumber.StartsWith("OFT-INV-", StringComparison.Ordinal)
                        && x.ContractMilestone is { } m && m.ContractVersionId == contract.ContractVersions
                            .SingleOrDefault(v => v.VersionNo == contract.CurrentVersionNo)?.ContractVersionId
                        && m.Amount > m.PaidAmount && x.InvoiceStatus is ("Issued" or "PartiallyPaid"),
                    OverdueAtUtc = overdueAt,
                    IsOverdue = isOverdue,
                    OverdueReminderElapsed = reminderElapsed,
                    SupportRequested = supportRequestedIds.Contains(x.InvoiceId),
                };
            }).ToList();
    }

    private static List<OfftakeShipment> Shipments(IEnumerable<SellerOrder> orders, ContractVersion? version = null,
        bool active = false, DateOnly? validUntil = null, DateTime? nowUtc = null)
    {
        var now = nowUtc ?? DateTime.UtcNow;
        return orders.SelectMany(x => x.Shipments).OrderBy(x => x.ShipmentId)
            .Select(x =>
            {
                var due = x.ShippedAt is DateTime shipped ? (DateTime?)OfftakeContractRules.InspectionDeadline(shipped) : null;
                return new OfftakeShipment(x.TrackingNumber, x.PlannedDeliveryAt,
                    x.ShippedAt, x.DeliveredAt, x.ShipmentStatus)
                {
                    Id = x.ShipmentId, SellerOrderId = x.SellerOrderId,
                    CanInspect = active && version != null && x.ContractMilestone?.ContractVersionId == version.ContractVersionId
                        && OfftakeContractRules.CanInspect(x)
                        && validUntil is { } until && OfftakeContractRules.ShippedWithinValidity(x, until),
                    InspectionDueAt = due,
                    InspectionOverdue = OfftakeContractRules.CanInspect(x) && due is DateTime deadline && deadline <= now,
                    Items = x.ShipmentItems.Select(i =>
                    {
                        var allocation = i.OrderItemBatchAllocation;
                        return new OfftakeShipmentLine(i.ShipmentItemId, allocation.OrderItem.ProductNameSnapshot ?? "Sản phẩm",
                            allocation.HarvestBatch.BatchCode, allocation.OrderItem.UnitSnapshot, i.ShippedQuantity,
                            i.ReceivedQuantity, i.AcceptedQuantity, i.QualityResult, i.ReconciliationStatus);
                    }).ToList()
                };
            }).ToList();
    }
}
