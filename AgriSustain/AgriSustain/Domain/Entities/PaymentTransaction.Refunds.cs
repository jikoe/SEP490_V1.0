namespace AgriSustain.Domain.Entities;

/// <summary>How much of a captured payment can still be refunded (UC-CS-01, UC-FIN-03).</summary>
public partial class PaymentTransaction
{
    public const string StatusRefunded = "Refunded";

    /// <summary>A retail transfer that never paid its order and was sent back in full (GBR-37). Not money collected.</summary>
    public const string StatusReturnedToPayer = "ReturnedToPayer";

    public bool IsCaptured => PaymentStatus is "Success" or "Succeeded" or "Paid" or "Completed";

    public decimal ReservedRefundAmount =>
        RefundTransactions.Where(refund => refund.ReservesPayment).Sum(refund => refund.Amount);

    public decimal RefundableAmount => IsCaptured ? decimal.Max(0, Amount - ReservedRefundAmount) : 0;

    /// <summary>
    /// Once completed refunds cover the whole amount: a captured payment becomes Refunded; a retail transfer that
    /// never paid its order (AmountMismatch / Unmatched) becomes ReturnedToPayer, so it is not counted as collected.
    /// </summary>
    public void MarkRefundedWhenSettled()
    {
        decimal completed = RefundTransactions
            .Where(refund => refund.RefundStatus == RefundTransaction.StatusCompleted)
            .Sum(refund => refund.Amount);
        if (completed < Amount)
        {
            return;
        }

        if (IsCaptured)
        {
            PaymentStatus = StatusRefunded;
        }
        else if (PaymentPurpose == "RetailOrderPayment" && PaymentStatus is "AmountMismatch" or "Unmatched")
        {
            PaymentStatus = StatusReturnedToPayer;
        }
    }
}
