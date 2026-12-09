using AgriSustain.Application.Services.Refunds;
using AgriSustain.Domain.Entities;
using Xunit;

namespace AgriSustain.UnitTests.Refunds;

// GBR-37: refund deadline and classification of a transfer that cannot pay its order.
public sealed class TransferErrorRefundsTests
{
    private static Order Order(string status = "PendingPayment", DateTime? expires = null) => new()
    {
        OrderId = 1, OrderCode = "RC-1", OrderType = "Retail", OrderStatus = status, BuyerUserId = 7,
        FinalAmount = 175700, ReservationExpiresAt = expires ?? new DateTime(2026, 12, 9, 12, 0, 0, DateTimeKind.Utc)
    };

    [Theory]
    // Received (UTC)                 working days, due (Vietnam date)
    [InlineData("2026-12-04T06:45:00", 2, "08/12/2026")] // Friday -> Tuesday
    [InlineData("2026-12-07T02:00:00", 2, "09/12/2026")] // Monday -> Wednesday
    [InlineData("2026-12-05T03:00:00", 1, "07/12/2026")] // Saturday -> Monday
    [InlineData("2026-12-04T18:30:00", 2, "08/12/2026")] // Friday 23:30 UTC = Saturday 01:30 VN -> Tuesday
    public void DueAt_CountsWorkingDaysInVietnam(string received, int days, string expected)
    {
        DateTime due = TransferErrorRefunds.DueAt(DateTime.Parse(received), days);
        Assert.Equal(expected, TransferErrorRefunds.LocalDate(due));
        Assert.Equal(16, due.Hour); // 23:59:59 Vietnam time
    }

    [Fact]
    public void Classify_WaitingOrderWithinReservation_IsAmountMismatch() =>
        Assert.Equal(TransferErrorKind.AmountMismatch,
            TransferErrorRefunds.Classify(Order(), new DateTime(2026, 12, 9, 11, 0, 0, DateTimeKind.Utc), 100000m));

    [Fact]
    public void Classify_AfterReservationOrCancelled_IsLatePayment()
    {
        Assert.Equal(TransferErrorKind.LatePayment,
            TransferErrorRefunds.Classify(Order(), new DateTime(2026, 12, 9, 13, 0, 0, DateTimeKind.Utc), 100000m));
        Assert.Equal(TransferErrorKind.LatePayment,
            TransferErrorRefunds.Classify(Order("Cancelled"), new DateTime(2026, 12, 9, 11, 0, 0, DateTimeKind.Utc), 100000m));
    }

    [Fact]
    public void Classify_OrderWithCapturedPayment_IsAlreadyPaid()
    {
        var order = Order("Pending");
        order.PaymentTransactions.Add(new PaymentTransaction { PaymentStatus = "Success", Amount = 175700 });
        Assert.Equal(TransferErrorKind.AlreadyPaid,
            TransferErrorRefunds.Classify(order, new DateTime(2026, 12, 9, 11, 0, 0, DateTimeKind.Utc), 100000m));
    }

    [Fact]
    public void Classify_ExactAmountInTime_IsReferenceMismatch_WithItsOwnReason()
    {
        var order = Order();
        var kind = TransferErrorRefunds.Classify(order, new DateTime(2026, 12, 9, 11, 0, 0, DateTimeKind.Utc), 175700m);
        Assert.Equal(TransferErrorKind.ReferenceMismatch, kind);
        Assert.Contains("Nội dung chuyển khoản không khớp", TransferErrorRefunds.Reason(kind, order, 175700m));
        Assert.DoesNotContain("Số tiền chuyển", TransferErrorRefunds.Reason(kind, order, 175700m));
    }

    [Fact]
    public void Create_RefundsWholeAmount_AndUsesDefaultAccount()
    {
        var order = Order();
        var payment = new PaymentTransaction { Amount = 100000, Order = order };
        var account = new UserBankAccount { BankCode = "VCB", AccountNumber = "0123456789", AccountHolder = "A" };
        var now = new DateTime(2026, 12, 9, 3, 0, 0, DateTimeKind.Utc);
        var refund = TransferErrorRefunds.Create(payment, order, account, TransferErrorKind.AmountMismatch,
            "SEPAY-1", TransferErrorRefunds.DueAt(now, 2), now);

        Assert.Equal((100000m, "Pending", "transfer-refund:SEPAY-1", "0123456789", (DateTime?)now),
            (refund.Amount, refund.RefundStatus, refund.RequestKey, refund.ReceiverAccountNumber,
                refund.ReceiverAccountProvidedAt));
        Assert.True(TransferErrorRefunds.IsTransferRefund(refund));
        Assert.Contains("11/12/2026", refund.Reason);
    }

    [Fact]
    public void CustomerMessage_WithoutAccount_AsksForOne()
    {
        var order = Order();
        var payment = new PaymentTransaction { Amount = 100000 };
        var now = new DateTime(2026, 12, 9, 3, 0, 0, DateTimeKind.Utc);
        var due = TransferErrorRefunds.DueAt(now, 2);
        var refund = TransferErrorRefunds.Create(payment, order, null, TransferErrorKind.AmountMismatch, "S", due, now);

        string text = TransferErrorRefunds.CustomerMessage(TransferErrorKind.AmountMismatch, order, refund, due, true);
        Assert.Contains("trang Hoàn tiền", text);
        Assert.Contains("11/12/2026", text);
        Assert.Null(refund.ReceiverAccountProvidedAt);
    }

    [Theory]
    // Status before, purpose, completed amount -> status after (GBR-37: a returned transfer is not money collected)
    [InlineData("AmountMismatch", "RetailOrderPayment", 100000, "ReturnedToPayer")]
    [InlineData("Unmatched", "RetailOrderPayment", 100000, "ReturnedToPayer")]
    [InlineData("AmountMismatch", "RetailOrderPayment", 60000, "AmountMismatch")] // not fully returned yet
    [InlineData("Unmatched", "ContractDeposit", 100000, "Unmatched")] // other flows keep their own handling
    [InlineData("Success", "RetailOrderPayment", 100000, "Refunded")] // captured payment: unchanged rule
    public void MarkRefundedWhenSettled_SetsStatusByWhetherMoneyWasCollected(
        string before, string purpose, int completed, string after)
    {
        var payment = new PaymentTransaction { Amount = 100000, PaymentStatus = before, PaymentPurpose = purpose };
        payment.RefundTransactions.Add(new RefundTransaction
        {
            Amount = completed, RefundStatus = RefundTransaction.StatusCompleted, PaymentTransaction = payment
        });

        payment.MarkRefundedWhenSettled();

        Assert.Equal(after, payment.PaymentStatus);
    }
}
