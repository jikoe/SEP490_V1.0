using System.Security.Cryptography;
using System.Text;
using AgriSustain.Application.DTOs.Refunds;
using AgriSustain.Domain.Entities;

namespace AgriSustain.Application.Services.Refunds;

public sealed class RejectedOrderRefundRules
{
    public static bool Succeeded(RefundTransaction refund) =>
        refund.RefundStatus is "Completed" or "Succeeded" or "Success";

    internal static (decimal PaidShare, decimal CommittedShare, decimal AvailableForRequest)
        SellerBalance(RejectedOrderRefundContext context)
    {
        var refund = context.Refund;
        var order = context.Order;
        var payments = order.Order.PaymentTransactions
            .Append(refund.PaymentTransaction)
            .DistinctBy(payment => payment.PaymentTransactionId)
            .ToList();
        var captured = payments.Where(FinancePaymentRules.IsCaptured).ToList();
        var allocations = captured.SelectMany(payment => payment.PaymentInvoiceAllocations)
            .Where(allocation => allocation.Invoice?.SellerOrderId == order.SellerOrderId)
            .ToList();
        if (refund.PaymentInvoiceAllocation is { } ownAllocation
            && ownAllocation.Invoice.SellerOrderId == order.SellerOrderId
            && allocations.All(allocation => allocation.PaymentInvoiceAllocationId != ownAllocation.PaymentInvoiceAllocationId))
            allocations.Add(ownAllocation);

        decimal paidShare = OrderRefundService.VerifiedSellerShare(
            order, captured.Sum(payment => payment.Amount), allocations
        );
        string prefix = $"farmer-reject:{order.SellerOrderId}:";
        var allocationIds = allocations.Select(allocation => allocation.PaymentInvoiceAllocationId).ToHashSet();
        decimal committedShare = payments.SelectMany(payment => payment.RefundTransactions)
            .Where(item => item.RefundTransactionId != refund.RefundTransactionId && item.ReservesPayment)
            .Where(item => item.RequestKey.StartsWith(prefix, StringComparison.Ordinal)
                || item.PaymentInvoiceAllocationId is long allocationId && allocationIds.Contains(allocationId))
            .Sum(item => item.Amount);
        decimal remainingOnPayment = refund.PaymentTransaction.Amount
            - refund.PaymentTransaction.RefundTransactions
                .Where(item => item.RefundTransactionId != refund.RefundTransactionId && item.ReservesPayment)
                .Sum(item => item.Amount);
        return (paidShare, committedShare, Math.Max(0, Math.Min(paidShare - committedShare, remainingOnPayment)));
    }

    public bool Eligible(RejectedOrderRefundContext context, DateTime now)
    {
        var r = context.Refund;
        var account = context.Account;
        var payment = r.PaymentTransaction;
        bool paid =
            payment.PaidAt.HasValue
            && payment.PaymentStatus is "Paid" or "Success" or "Succeeded" or "Completed";
        var balance = SellerBalance(context);
        return r.RefundStatus == "Pending"
            && context.Order.Status == "Cancelled"
            && context.Order.Order.BuyerUser.Role == "RetailCustomer"
            && paid
            && r.Amount > 0
            && r.Amount == decimal.Floor(r.Amount)
            && r.Amount <= balance.AvailableForRequest
            && (
                r.PaymentInvoiceAllocation == null
                    ? context.Order.Order.SellerOrders.Count == 1
                        || OrderRefundService.SplitsByFarmAmount(context.Order)
                    : (
                        r.PaymentInvoiceAllocation.Invoice.SellerOrderId
                            == context.Order.SellerOrderId
                        && payment
                            .RefundTransactions.Where(x =>
                                x.RefundTransactionId != r.RefundTransactionId
                                && x.PaymentInvoiceAllocationId == r.PaymentInvoiceAllocationId
                                && x.ReservesPayment
                            )
                            .Sum(x => x.Amount) + r.Amount <= r.PaymentInvoiceAllocation.Amount
                    )
            )
            && account != null
            && account.VerificationStatus == "Verified"
            && account.VerifiedAt.HasValue
            && account.BankCodeNavigation.IsActive
            && !(account.PayoutHoldUntil > now)
            && account.BankCode == r.ReceiverBankCode
            && account.AccountNumber == r.ReceiverAccountNumber
            && account.AccountHolder == r.ReceiverAccountHolder;
    }

    public string Version(RejectedOrderRefundContext context)
    {
        var r = context.Refund;
        string value = System.Text.Json.JsonSerializer.Serialize(
            new
            {
                r.RefundTransactionId,
                r.RefundStatus,
                r.Amount,
                r.ReceiverBankCode,
                r.ReceiverAccountNumber,
                r.ReceiverAccountHolder,
                context.Order.Status,
                context.Order.FinalAmount,
                context.Account?.UserBankAccountId,
                context.Account?.UpdatedAt,
                context.Account?.PayoutHoldUntil,
                context.Account?.VerificationStatus,
                context.Account?.VerifiedAt,
                BankActive = context.Account?.BankCodeNavigation.IsActive,
                Refunds = r
                    .PaymentTransaction.RefundTransactions.OrderBy(x => x.RefundTransactionId)
                    .Select(x => new
                    {
                        x.RefundTransactionId,
                        x.Amount,
                        x.RefundStatus,
                    }),
            }
        );
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    }
}
