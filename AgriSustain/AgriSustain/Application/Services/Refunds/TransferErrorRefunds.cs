using AgriSustain.Domain.Entities;

namespace AgriSustain.Application.Services.Refunds;

/// <summary>Why a bank credit for a retail order could not pay it (UC-RC-03 AF3, AF8).</summary>
public enum TransferErrorKind
{
    /// <summary>The amount differs from the order total while the order still waits for payment.</summary>
    AmountMismatch,
    /// <summary>The order's reservation had expired or the order was cancelled when the money arrived.</summary>
    LatePayment,
    /// <summary>The order had already been paid by an earlier transfer.</summary>
    AlreadyPaid,
    /// <summary>The exact amount arrived in time, but the content does not match the order's waiting payment.</summary>
    ReferenceMismatch
}

/// <summary>
/// GBR-37: a bank credit that cannot pay its retail order is refunded in full. The system creates one Pending refund
/// request for the whole amount at once, tells the RetailCustomer and Finance Staff, and promises the refund within
/// a configured number of working days. Finance Staff process it in UC-FIN-03.
/// </summary>
public static class TransferErrorRefunds
{
    public const string RequestKeyPrefix = "transfer-refund:";
    public const string NotificationType = "RefundEmail";
    public const int DefaultWorkingDays = 2;
    private static readonly TimeSpan s_vietnamOffset = TimeSpan.FromHours(7);

    public static bool IsTransferRefund(RefundTransaction refund) =>
        refund.RequestKey.StartsWith(RequestKeyPrefix, StringComparison.Ordinal);

    /// <summary>Only retail purchases (retail checkout or pre-order) by a RetailCustomer get an automatic refund.</summary>
    public static bool AppliesTo(Order order) => order.OrderType is "Retail" or "PreOrder";

    public static TransferErrorKind Classify(Order order, DateTime paidAt, decimal amount) =>
        order.PaymentTransactions.Any(p => FinancePaymentRules.Captured.Contains(p.PaymentStatus))
            ? TransferErrorKind.AlreadyPaid
            : order.OrderStatus is not "PendingPayment" || order.ReservationExpiresAt < paidAt
                ? TransferErrorKind.LatePayment
                : amount == order.FinalAmount ? TransferErrorKind.ReferenceMismatch : TransferErrorKind.AmountMismatch;

    /// <summary>
    /// The refund deadline: <paramref name="workingDays"/> working days (Monday to Friday, Vietnam time) after the
    /// money arrived, at the end of that day in Vietnam (23:59:59, returned in UTC).
    /// </summary>
    public static DateTime DueAt(DateTime receivedAtUtc, int workingDays)
    {
        DateTime day = (receivedAtUtc + s_vietnamOffset).Date;
        int left = Math.Max(1, workingDays);
        while (left > 0)
        {
            day = day.AddDays(1);
            if (day.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday))
            {
                left--;
            }
        }
        return day.AddDays(1).AddSeconds(-1) - s_vietnamOffset;
    }

    public static string LocalDate(DateTime utc) => (utc + s_vietnamOffset).ToString("dd/MM/yyyy");

    public static string Reason(TransferErrorKind kind, Order order, decimal amount) => kind switch
    {
        TransferErrorKind.AmountMismatch =>
            $"Số tiền chuyển {amount:N0} đ không khớp tổng đơn {order.FinalAmount:N0} đ của đơn {order.OrderCode}.",
        TransferErrorKind.AlreadyPaid =>
            $"Đơn {order.OrderCode} đã được thanh toán trước đó; khoản {amount:N0} đ là khoản chuyển thừa.",
        TransferErrorKind.ReferenceMismatch =>
            $"Nội dung chuyển khoản không khớp mã thanh toán của đơn {order.OrderCode}.",
        _ => $"Tiền về khi đơn {order.OrderCode} đã hết hạn giữ hàng hoặc đã bị hủy."
    };

    /// <summary>
    /// The Pending refund of the whole credited amount, with the buyer's default receiving account when one is saved
    /// (otherwise the RetailCustomer provides it on the Refunds page, UC-FIN-08).
    /// </summary>
    /// <remarks>The refund deadline is part of the reason, so Finance Staff and the RetailCustomer see the same date.</remarks>
    public static RefundTransaction Create(PaymentTransaction payment, Order order, UserBankAccount? account,
        TransferErrorKind kind, string transactionCode, DateTime dueAt, DateTime now) => new()
    {
        PaymentTransaction = payment,
        // Replaced by the Finance Staff member who records the transfer, as for a Farmer-rejection refund.
        ProcessedByUserId = order.BuyerUserId,
        RefundCode = "TRF" + Guid.NewGuid().ToString("N")[..20].ToUpperInvariant(),
        Amount = payment.Amount,
        Reason = $"{Reason(kind, order, payment.Amount)} Hạn hoàn: {LocalDate(dueAt)}.",
        RefundStatus = RefundTransaction.StatusPending,
        RequestKey = (RequestKeyPrefix + transactionCode)[..Math.Min(100, RequestKeyPrefix.Length + transactionCode.Length)],
        ReceiverBankCode = account?.BankCode,
        ReceiverAccountNumber = account?.AccountNumber,
        ReceiverAccountHolder = account?.AccountHolder,
        ReceiverAccountProvidedAt = account is null ? null : now
    };

    /// <summary>MSG227: the RetailCustomer is told what arrived, why it cannot pay the order and when it comes back.</summary>
    public static string CustomerMessage(TransferErrorKind kind, Order order, RefundTransaction refund, DateTime dueAt,
        bool needsAccount)
    {
        string why = kind switch
        {
            TransferErrorKind.AmountMismatch =>
                $"số tiền không khớp tổng đơn {order.FinalAmount:N0} đ nên đơn chưa được thanh toán. "
                + "Nếu đơn còn trong thời gian giữ hàng, bạn có thể chuyển lại đúng số tiền.",
            TransferErrorKind.AlreadyPaid => "đơn đã được thanh toán trước đó.",
            TransferErrorKind.ReferenceMismatch =>
                "nội dung chuyển khoản không khớp mã thanh toán của đơn nên đơn chưa được thanh toán. "
                + "Nếu đơn còn trong thời gian giữ hàng, bạn có thể chuyển lại với đúng nội dung trên màn hình thanh toán.",
            _ => "đơn đã hết thời gian giữ hàng hoặc đã bị hủy nên không thể thanh toán."
        };
        string account = needsAccount
            ? " Vui lòng cung cấp tài khoản nhận hoàn tiền tại trang Hoàn tiền để được chuyển khoản."
            : "";
        return $"Hệ thống đã nhận {refund.Amount:N0} đ cho đơn {order.OrderCode}, nhưng {why} "
            + $"Toàn bộ khoản này sẽ được hoàn lại (mã {refund.RefundCode}) chậm nhất ngày {LocalDate(dueAt)}.{account}";
    }

    /// <summary>MSG228: the request sent to Finance Staff, with the deadline.</summary>
    public static string FinanceMessage(TransferErrorKind kind, Order order, RefundTransaction refund, DateTime dueAt) =>
        $"Yêu cầu hoàn tiền {refund.RefundCode}: {refund.Amount:N0} đ cho đơn {order.OrderCode}. "
        + $"{Reason(kind, order, refund.Amount)} Hạn hoàn: {LocalDate(dueAt)}. Xử lý tại màn hình Xử lý hoàn tiền.";

    /// <summary>MSG229: a credit whose content names no order; Finance Staff identify the sender.</summary>
    public static string UnidentifiedMessage(string transactionCode, decimal amount, string? content) =>
        $"Đã nhận khoản chuyển khoản {amount:N0} đ (mã {transactionCode}) không xác định được đơn hàng"
        + (string.IsNullOrWhiteSpace(content) ? "." : $", nội dung \"{content.Trim()}\".")
        + " Vui lòng tìm người chuyển và gắn khoản này với đơn hàng tại màn hình Giao dịch chưa khớp để hoàn tiền.";
}
