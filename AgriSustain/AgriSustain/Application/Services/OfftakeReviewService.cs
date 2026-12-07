using System.Text.Json;
using AgriSustain.Application.Common;
using AgriSustain.Application.DTOs.Offtake;
using AgriSustain.Application.Interfaces;
using AgriSustain.Domain.Entities;
using AgriSustain.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;

namespace AgriSustain.Application.Services;

public sealed class OfftakeReviewService(
    OfftakeReviewRepository repository,
    IUseCaseUnitOfWork unitOfWork,
    ICurrentActor actor,
    IFarmerComplaintFiles files,
    TimeProvider clock)
{
    public async Task<FeatureResult<object>> ListAsync(OfftakeReviewQuery input, CancellationToken ct)
    {
        if (!await repository.CanReviewAsync(actor.UserId, ct))
            return Fail("FORBIDDEN", OfftakeReviewMessages.Forbidden);

        var query = repository.Requests().AsNoTracking();
        var keyword = input.Keyword?.Trim();
        if (!string.IsNullOrEmpty(keyword))
        {
            long id = long.TryParse(keyword.StartsWith("TERM-", StringComparison.OrdinalIgnoreCase)
                ? keyword[5..] : keyword, out var parsed) ? parsed : 0;
            query = query.Where(x => x.ContractTerminationRequestId == id
                || x.B2bcontract.ContractNumber.Contains(keyword));
        }
        var now = clock.GetUtcNow().UtcDateTime;
        var evidenceEntries = repository.EvidenceEntries();
        var waitingIds = evidenceEntries.Where(x => x.DueAt > now
            && !evidenceEntries.Any(y => y.ResponseToId == x.OfftakeTerminationEvidenceId))
            .Select(x => x.ContractTerminationRequestId);
        query = input.Status switch
        {
            "PendingReview" => query.Where(x =>
                (x.RequestStatus == "PendingReview" || x.RequestStatus == "Pending")
                && !waitingIds.Contains(x.ContractTerminationRequestId)),
            "WaitingEvidence" => query.Where(x =>
                (x.RequestStatus == "PendingReview" || x.RequestStatus == "Pending")
                && waitingIds.Contains(x.ContractTerminationRequestId)),
            "Approved" or "Rejected" or "Cancelled" => query.Where(x => x.RequestStatus == input.Status),
            _ => query,
        };

        const int pageSize = 10;
        var total = await query.CountAsync(ct);
        var page = Math.Clamp(input.Page, 1, Math.Max(1, (int)Math.Ceiling(total / (double)pageSize)));
        var items = await query.OrderByDescending(x => x.RequestedAt).ThenByDescending(x => x.ContractTerminationRequestId)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(x => new
            {
                id = x.ContractTerminationRequestId,
                x.B2bcontract.ContractNumber,
                contractStatus = x.B2bcontract.Status,
                requestStatus = x.RequestStatus == "PendingReview" || x.RequestStatus == "Pending"
                    ? (waitingIds.Contains(x.ContractTerminationRequestId)
                        ? "WaitingEvidence" : "PendingReview") : x.RequestStatus,
                requester = x.RequestedByUser.FullName,
                x.RequestedAt,
            }).ToListAsync(ct);
        return FeatureResult<object>.Ok(new { items, total, page, pageSize });
    }

    public async Task<FeatureResult<object>> DetailAsync(long id, CancellationToken ct)
    {
        if (!await repository.CanReviewAsync(actor.UserId, ct))
            return Fail("FORBIDDEN", OfftakeReviewMessages.Forbidden);
        var request = await repository.FindAsync(id, tracked: false, ct);
        if (request is null)
            return Fail("NOT_FOUND", OfftakeReviewMessages.NotFound);
        var contract = request.B2bcontract;
        var version = contract.ContractVersions.FirstOrDefault(x => x.VersionNo == contract.CurrentVersionNo);
        var decision = await repository.GetDecisionAsync(id, ct);
        var paid = contract.PaymentTransactions.Where(x => x.PaidAt.HasValue && OfftakeContractRules.Verified(x.PaymentStatus)).ToList();
        var deposits = paid.Where(x => x.PaymentPurpose.Contains("Deposit", StringComparison.OrdinalIgnoreCase)).ToList();
        var refunds = deposits.SelectMany(x => x.RefundTransactions).ToList();
        var entries = await repository.EvidenceEntriesAsync(id, ct);
        var waiting = OfftakeTermination.IsOpen(request)
            && OfftakeTerminationEvidenceService.PendingEvidence(entries, clock.GetUtcNow().UtcDateTime);
        var evidence = await EvidenceAsync(request, ct);
        return FeatureResult<object>.Ok(new
        {
            id,
            contract.ContractNumber,
            contractStatus = contract.Status,
            requestStatus = waiting ? "WaitingEvidence"
                : request.RequestStatus == "Pending" ? "PendingReview" : request.RequestStatus,
            request.Reason,
            requester = request.RequestedByUser.FullName,
            request.RequestedAt,
            farmer = contract.FarmerProfile.FarmName,
            buyer = contract.WholesaleBuyerProfile.CompanyName,
            terms = version?.TermsAndConditions,
            delivered = version?.ContractMilestones.Sum(x => x.DeliveredQuantity) ?? 0,
            accepted = version?.ContractMilestones.Sum(x => x.AcceptedQuantity) ?? 0,
            verifiedPayments = paid.Sum(x => x.Amount),
            verifiedDeposit = deposits.Sum(x => x.Amount),
            allocatedDeposit = deposits.SelectMany(x => x.ContractDepositAllocations)
                .SelectMany(x => x.PaymentInvoiceAllocations).Sum(x => x.Amount),
            refunded = refunds.Where(x => x.RefundStatus is "Completed" or "Success" or "Succeeded").Sum(x => x.Amount),
            refundPending = refunds.Where(x => x.RefundStatus is not ("Completed" or "Success" or "Succeeded" or "Rejected" or "Cancelled"))
                .Sum(x => x.Amount),
            available = OfftakeTermination.Refundable(contract),
            evidence = evidence.Select(x => new { x.Id, x.Party, x.Description, x.SubmittedAt, hasFile = !string.IsNullOrEmpty(x.Url) }),
            evidenceEntries = OfftakeTerminationEvidenceService.Describe(entries, contract),
            canRequestEvidence = OfftakeTermination.IsOpen(request)
                && OfftakeTermination.Eligible(contract)
                && await repository.IsLatestAsync(contract.B2bcontractId, id, ct),
            canDecide = !waiting && OfftakeTermination.IsOpen(request) && OfftakeTermination.Eligible(contract)
                && await repository.IsLatestAsync(contract.B2bcontractId, id, ct),
            decision,
            financePending = decision?.FinanceStatus == "Pending" || refunds.Any(x =>
                x.ContractTerminationRequestId == id && x.RefundStatus is not
                    ("Completed" or "Success" or "Succeeded" or "Rejected" or "Cancelled")),
            request.DecisionReason,
            request.ResolvedAt,
            reviewer = decision is null ? null : await repository.ReviewerNameAsync(decision.ReviewerUserId, ct),
        });
    }

    public async Task<FeatureResult<object>> DecideAsync(long id, OfftakeReviewInput input, CancellationToken ct)
    {
        if (!await repository.CanReviewAsync(actor.UserId, ct))
            return Fail("FORBIDDEN", OfftakeReviewMessages.Forbidden);
        if (input.Decision is not ("Approve" or "Reject"))
            return Field(nameof(input.Decision), OfftakeReviewMessages.Decision);
        if (!OfftakeContractRules.Text(input.Reason, 500))
            return Field(nameof(input.Reason), OfftakeReviewMessages.Decision);

        var approve = input.Decision == "Approve";
        if (approve && !string.IsNullOrWhiteSpace(input.FaultParty) && input.FaultParty is not ("Farmer" or "WholesaleBuyer"))
            return Field(nameof(input.FaultParty), OfftakeReviewMessages.Decision);
        if (approve && !OfftakeContractRules.Text(input.SettlementBasis, 2000))
            return Field(nameof(input.SettlementBasis), OfftakeReviewMessages.Settlement);
        if (approve && (!ValidAmount(input.Amount)
            || input.Disposition is not (null or "Refund")
            || input.AdditionalAmount != 0 || !string.IsNullOrEmpty(input.AdditionalBeneficiary)))
        {
            return Field(nameof(input.Amount), OfftakeReviewMessages.Settlement);
        }

        try
        {
            await using var tx = await unitOfWork.BeginAsync(ct);
            var contractId = await repository.Requests().Where(x => x.ContractTerminationRequestId == id)
                .Select(x => (long?)x.B2bcontractId).SingleOrDefaultAsync(ct);
            if (!contractId.HasValue)
                return Fail("NOT_FOUND", OfftakeReviewMessages.NotFound);
            await repository.LockContractAsync(contractId.Value, ct);
            var request = await repository.FindAsync(id, tracked: true, ct);
            if (request is null || !OfftakeTermination.IsOpen(request) || !OfftakeTermination.Eligible(request.B2bcontract)
                || !await repository.IsLatestAsync(contractId.Value, id, ct))
                return Fail("CONFLICT", OfftakeReviewMessages.Stale);

            var contract = request.B2bcontract;
            if (approve && input.Amount > OfftakeTermination.Refundable(contract))
                return Field(nameof(input.Amount), OfftakeReviewMessages.Settlement);
            var entries = await repository.EvidenceEntriesAsync(id, ct);
            if (OfftakeTerminationEvidenceService.PendingEvidence(entries, clock.GetUtcNow().UtcDateTime))
            {
                return Fail("CONFLICT", OfftakeWorkflowMessages.Changed);
            }

            var requiresFinance = approve && input.Amount > 0;
            List<long> finance = requiresFinance ? await repository.FinanceUsersAsync(ct) : [];
            var now = clock.GetUtcNow().UtcDateTime;
            var before = new { contract.Status, request.RequestStatus };
            request.SettlementAmount = approve ? input.Amount : null;
            if (!OfftakeTermination.Decide(contract, request, actor.UserId, approve, input.Reason, now))
                return Fail("CONFLICT", OfftakeReviewMessages.Stale);

            var decision = new ContractTerminationReview
            {
                ContractTerminationRequestId = id,
                ReviewerUserId = actor.UserId,
                FaultParty = approve && !string.IsNullOrWhiteSpace(input.FaultParty) ? input.FaultParty : null,
                SettlementBasis = approve ? input.SettlementBasis!.Trim() : null,
                Disposition = requiresFinance ? "Refund" : null,
                Amount = approve ? input.Amount : 0,
            };
            long[] recipients = [contract.FarmerProfile.UserId, contract.WholesaleBuyerProfile.UserId];
            var eventKey = $"support-termination:{id}";
            var notices = OfftakeContractNotices.Create(contract, recipients, approve ? "MSG160" : "MSG161",
                eventKey, now, request.DecisionReason);
            if (requiresFinance)
                notices = notices.Concat(OfftakeContractNotices.Create(contract, finance, "MSG-OC-14",
                    eventKey + ":finance", now, OfftakeReviewMessages.FinanceReference(decision)));
            if (requiresFinance)
            {
                notices = notices.Concat(OfftakeContractNotices.Create(contract,
                    [contract.WholesaleBuyerProfile.UserId], "MSG-OC-19",
                    eventKey + ":account", now));
            }

            repository.Record(decision, new AuditLog
            {
                PerformedByUserId = actor.UserId,
                EntityType = "FarmerOfftakeContract",
                EntityId = contract.B2bcontractId,
                Action = OfftakeReviewMessages.DecisionAuditAction,
                OldValue = JsonSerializer.Serialize(before),
                NewValue = JsonSerializer.Serialize(new { decision, contract.Status, request.RequestStatus }),
                Reason = request.DecisionReason,
                OccurredAt = now,
            }, notices);
            await unitOfWork.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return FeatureResult<object>.Ok(new
            {
                message = $"{OfftakeReviewMessages.Saved} TERM-{id}.",
                requestStatus = request.RequestStatus,
                contractStatus = contract.Status,
            });
        }
        catch (DbUpdateConcurrencyException)
        {
            return Fail("CONFLICT", OfftakeReviewMessages.Stale);
        }
        catch (DbUpdateException)
        {
            return Fail("SAVE_FAILED", OfftakeReviewMessages.SaveFailed);
        }
    }

    public async Task<string?> EvidencePathAsync(long id, long evidenceId, CancellationToken ct)
    {
        if (!await repository.CanReviewAsync(actor.UserId, ct))
            return null;
        var request = await repository.FindAsync(id, tracked: false, ct);
        if (request is null)
            return null;
        var evidence = (await EvidenceAsync(request, ct)).FirstOrDefault(x => x.Id == evidenceId);
        return evidence?.Url is { Length: > 0 } url ? files.Resolve(evidence.UserId, url) : null;
    }

    private async Task<List<EvidenceItem>> EvidenceAsync(ContractTerminationRequest request, CancellationToken ct)
    {
        var contract = request.B2bcontract;
        var farmer = contract.FarmerProfile.UserId;
        var buyer = contract.WholesaleBuyerProfile.UserId;
        var evidence = new List<EvidenceItem>
        {
            new(0, request.RequestedByUserId, request.RequestedByUserId == farmer ? "Farmer" : "WholesaleBuyer",
                request.Reason, request.EvidenceUrl, request.RequestedAt),
        };
        var related = await repository.RelatedEvidenceAsync(contract.B2bcontractId, farmer, buyer, ct);
        evidence.AddRange(related.Select(x => new EvidenceItem(x.DisputeEvidenceId, x.SubmittedByUserId,
            x.SubmittedByUserId == farmer ? "Farmer" : "WholesaleBuyer", x.Description, x.FileUrl, x.SubmittedAt)));
        var entries = await repository.EvidenceEntriesAsync(
            request.ContractTerminationRequestId, ct);
        evidence.AddRange(entries.Where(x => x.FileUrl != null).Select(x => new EvidenceItem(
            -x.OfftakeTerminationEvidenceId, x.UserId,
            x.UserId == farmer ? "Farmer" : "WholesaleBuyer", x.Note, x.FileUrl, x.CreatedAt)));
        return evidence;
    }

    private static bool ValidAmount(decimal amount) =>
        amount is >= 0 and <= 9999999999999999m && decimal.Truncate(amount) == amount;

    private static FeatureResult<object> Fail(string code, string message) => FeatureResult<object>.Fail(code, message);
    private static FeatureResult<object> Field(string field, string message) =>
        new(null, new FeatureError("INVALID", message, new Dictionary<string, string[]> { [field] = [message] }));

    private sealed record EvidenceItem(long Id, long UserId, string Party, string? Description, string? Url, DateTime SubmittedAt);
}
