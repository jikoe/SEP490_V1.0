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

    public static IReadOnlyList<RefundTransaction> QueueOverdueRefunds(B2bcontract contract, string reason)
    {
        var refunds = new List<RefundTransaction>();
        foreach (var source in RefundSources(contract))
        {
            var key = $"OFD:{contract.B2bcontractId}:{source.Payment.PaymentTransactionId}";
            if (source.Amount <= 0 || source.Payment.RefundTransactions.Any(r => r.RequestKey == key))
            {
                continue;
            }

            refunds.Add(new RefundTransaction
            {
                PaymentTransaction = source.Payment,
                ContractDepositAllocation = source.Allocation,
                ProcessedByUserId = contract.WholesaleBuyerProfile.UserId,
                RefundCode = $"OFR-{contract.B2bcontractId}-{source.Payment.PaymentTransactionId}",
                RequestKey = key,
                Amount = source.Amount,
                Reason = reason,
                RefundStatus = RefundTransaction.StatusPending,
            });
        }

        return refunds;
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
                RefundStatus = "Pending",
            });
            amount -= tranche;
        }
        return true;
    }
}
