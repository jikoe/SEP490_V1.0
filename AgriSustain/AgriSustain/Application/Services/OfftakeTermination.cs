using AgriSustain.Domain.Entities;

namespace AgriSustain.Application.Services;

internal static class OfftakeTermination
{
    public static bool IsOpen(ContractTerminationRequest? request) =>
        request?.RequestStatus is "Pending" or "PendingReview";

    public static bool Eligible(B2bcontract contract) =>
        contract.Status is "AwaitingDeposit" or "Active";

    private static IEnumerable<(PaymentTransaction Payment, ContractDepositAllocation? Allocation,
        decimal Amount)> RefundSources(B2bcontract contract)
    {
        return contract.PaymentTransactions
            .Where(p => p.PaidAt.HasValue && OfftakeContractRules.Verified(p.PaymentStatus)
                && p.PaymentPurpose.Contains("Deposit", StringComparison.OrdinalIgnoreCase)
                && p.ContractDepositAllocations.Count <= 1)
            .OrderBy(p => p.PaymentTransactionId)
            .Select(p =>
            {
                var applied = p.ContractDepositAllocations.Sum(x =>
                    x.PaymentInvoiceAllocations.Sum(a => a.Amount));
                var refunded = p.RefundTransactions.Where(x => x.RefundStatus is not ("Rejected" or "Cancelled"))
                    .Sum(x => x.Amount);
                var allocation = p.ContractDepositAllocations.SingleOrDefault();
                var available = Math.Min(p.Amount, allocation?.Amount ?? p.Amount) - applied - refunded;
                return (p, allocation, Math.Max(0, available));
            });
    }

    public static IReadOnlyList<RefundTransaction> QueueOverdueRefunds(
        B2bcontract contract, string reason, DateTime? createdAtUtc = null) =>
        QueueBuyerRefunds(contract, contract.WholesaleBuyerProfile.UserId, "OFD", "OFR", reason, createdAtUtc);

    /// <summary>
    /// UC-WB-07 / UC-FIN-10: when the buyer agrees to settle a short delivery at the actual accepted quantity,
    /// any deposit remaining after covering the accepted invoice is refunded back to the WholesaleBuyer.
    /// </summary>
    public static IReadOnlyList<RefundTransaction> QueueBuyerSurplusRefunds(
        B2bcontract contract, long actor, string reason, DateTime? createdAtUtc = null) =>
        QueueBuyerRefunds(contract, actor, "OFS", "OFS", reason, createdAtUtc);

    private static IReadOnlyList<RefundTransaction> QueueBuyerRefunds(
        B2bcontract contract, long actor, string keyPrefix, string codePrefix, string reason, DateTime? createdAtUtc = null)
    {
        var createdAt = DateTime.SpecifyKind(createdAtUtc ?? DateTime.UtcNow, DateTimeKind.Utc);
        var refunds = new List<RefundTransaction>();
        foreach (var source in RefundSources(contract))
        {
            var key = $"{keyPrefix}:{contract.B2bcontractId}:{source.Payment.PaymentTransactionId}";
            if (source.Amount <= 0 || source.Payment.RefundTransactions.Any(r => r.RequestKey == key))
            {
                continue;
            }

            var refund = new RefundTransaction
            {
                PaymentTransaction = source.Payment,
                ContractDepositAllocation = source.Allocation,
                ProcessedByUserId = actor,
                RefundCode = $"{codePrefix}-{contract.B2bcontractId}-{source.Payment.PaymentTransactionId}",
                RequestKey = key,
                Amount = source.Amount,
                Reason = reason,
                OfftakeCreatedAtUtc = createdAt,
                RefundStatus = RefundTransaction.StatusPending,
            };
            source.Payment.RefundTransactions.Add(refund);
            refunds.Add(refund);
        }

        return refunds;
    }

    public static ContractTerminationRequest EndUnilaterally(
        B2bcontract contract, long actor, string reason, DateTime now)
    {
        var request = new ContractTerminationRequest
        {
            RequestedByUserId = actor,
            RequestedAt = now,
            ResolvedAt = now,
            RequestKind = "Unilateral",
            RequestStatus = "Approved",
            Reason = reason,
        };
        contract.TerminationRequests.Add(request);
        contract.Status = "Terminated";
        return request;
    }

    public static int QueueUnilateralFarmerRefunds(
        B2bcontract contract, ContractTerminationRequest request, DateTime? createdAtUtc = null)
    {
        if (request.RequestKind != "Unilateral" || request.RequestedByUserId != contract.FarmerProfile.UserId
            || HasOutstandingSettlement(contract))
            return 0;

        var refunds = QueueOverdueRefunds(contract, request.Reason, createdAtUtc);
        foreach (var refund in refunds)
            request.RefundTransactions.Add(refund);
        if (refunds.Count > 0)
            request.SettlementAmount = (request.SettlementAmount ?? 0) + refunds.Sum(r => r.Amount);

        return refunds.Count;
    }

    /// <summary>A DSP case of the contract is still open (Discussing, PendingReview, UnderReview or WaitingEvidence).</summary>
    internal static bool HasOpenDeliveryDispute(B2bcontract contract) =>
        contract.DisputeTickets.Any(x => x.DisputeReason == "ContractDeliveryDiscrepancy"
            && OfftakeContractRules.OpenDispute(x));

    internal static bool HasOutstandingSettlement(B2bcontract contract) =>
        contract.DisputeTickets.Any(x => x.DisputeReason == "ContractDeliveryDiscrepancy"
            && OfftakeContractRules.OpenDispute(x))
        || contract.SellerOrders.SelectMany(x => x.Shipments).Any(x => x.ShippedAt.HasValue
            && x.ShipmentItems.Any(i => i.ReconciliationStatus is not ("Accepted" or "Resolved")))
        || contract.ContractVersions.SelectMany(x => x.ContractMilestones).SelectMany(x => x.Invoices)
            .Any(x => x.InvoiceStatus is "Issued" or "PartiallyPaid");

    public static string? SettlementStatus(
        B2bcontract contract, ContractTerminationRequest request, IEnumerable<RefundTransaction> refunds)
    {
        if (request.RequestKind != "Unilateral")
            return null;

        var related = refunds.Where(x => x.ContractTerminationRequestId == request.ContractTerminationRequestId)
            .ToList();
        if (related.Count > 0)
            return related.All(x => x.RefundStatus == RefundTransaction.StatusCompleted)
                ? "Completed" : related.Any(x => x.RefundStatus == RefundTransaction.StatusNeedsReconciliation)
                    ? "NeedsReconciliation" : related.All(x => x.ReceiverAccountProvidedAt.HasValue)
                        ? "Processing" : "WaitingAccount";

        return Refundable(contract) > 0 || HasOutstandingSettlement(contract) ? "WaitingSettlement" : "NoRefund";
    }

    /// <summary>
    /// UC-WB-06 / UC-FIN-10: when the buyer terminates an Active contract the available deposit is paid out to the
    /// Farmer. Available = verified deposit − amount applied to recorded obligations − amount reserved by other
    /// tickets. One ticket per deposit payment; the RequestKey keeps every portion from being processed twice.
    /// </summary>
    public static IReadOnlyList<RefundTransaction> QueueFarmerPayout(
        B2bcontract contract, ContractTerminationRequest request, long actor, string reason, DateTime? createdAtUtc = null)
    {
        var createdAt = DateTime.SpecifyKind(createdAtUtc ?? DateTime.UtcNow, DateTimeKind.Utc);
        var payouts = new List<RefundTransaction>();
        foreach (var source in RefundSources(contract).ToList())
        {
            var key = RefundTransaction.FarmerPayoutKeyPrefix
                + contract.B2bcontractId + ":" + source.Payment.PaymentTransactionId;
            if (source.Amount <= 0 || source.Payment.RefundTransactions.Any(r => r.RequestKey == key))
            {
                continue;
            }

            var payout = new RefundTransaction
            {
                PaymentTransaction = source.Payment,
                ContractDepositAllocation = source.Allocation,
                ProcessedByUserId = actor,
                RefundCode = $"OFP-{contract.B2bcontractId}-{source.Payment.PaymentTransactionId}",
                RequestKey = key,
                Amount = source.Amount,
                Reason = reason,
                OfftakeCreatedAtUtc = createdAt,
                RefundStatus = RefundTransaction.StatusPending,
            };
            request.RefundTransactions.Add(payout);
            payouts.Add(payout);
        }

        return payouts;
    }

    public static decimal Refundable(B2bcontract contract) => RefundSources(contract).Sum(x => x.Amount);

    public static bool Decide(B2bcontract contract, ContractTerminationRequest request,
        long actor, bool accept, string? reason, DateTime now)
    {
        var amount = request.SettlementAmount ?? 0;
        var sources = accept ? RefundSources(contract).ToList() : [];
        if (accept && amount > sources.Sum(x => x.Amount))
        {
            return false;
        }
        request.ResolvedAt = now;
        request.DecisionReason = reason?.Trim();
        request.RequestStatus = accept ? "Approved" : "Rejected";
        if (!accept)
        {
            return true;
        }
        contract.Status = "Terminated";
        foreach (var source in sources)
        {
            var tranche = Math.Min(amount, source.Amount);
            if (tranche <= 0)
            {
                continue;
            }
            var key = $"OFF-RF-{request.ContractTerminationRequestId}-{source.Payment.PaymentTransactionId}";
            request.RefundTransactions.Add(new RefundTransaction
            {
                PaymentTransaction = source.Payment,
                ContractDepositAllocation = source.Allocation,
                ProcessedByUserId = actor,
                RefundCode = key,
                RequestKey = key,
                Amount = tranche,
                Reason = request.Reason,
                OfftakeCreatedAtUtc = now,
                RefundStatus = "Pending",
            });
            amount -= tranche;
        }
        return true;
    }
}
