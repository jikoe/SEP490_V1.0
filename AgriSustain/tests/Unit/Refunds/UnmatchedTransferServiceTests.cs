using AgriSustain.Application.Interfaces.Repositories;
using AgriSustain.Application.Services.Refunds;
using AgriSustain.Domain.Entities;
using AgriSustain.UnitTests.DuIte1;
using Xunit;

namespace AgriSustain.UnitTests.Refunds;

// GBR-37 case D: Finance Staff link a credit that names no order to a retail order, which refunds it in full.
public sealed class UnmatchedTransferServiceTests
{
    private sealed class Repository : IUnmatchedTransferRepository
    {
        public bool Finance = true;
        public PaymentTransaction? Payment = new()
        {
            PaymentTransactionId = 9, TransactionCode = "SEPAY-9", Amount = 50000, PaymentStatus = "Unmatched",
            PaymentPurpose = "RetailOrderPayment", PaidAt = new DateTime(2026, 12, 8, 2, 0, 0, DateTimeKind.Utc),
            WebhookPayload = "{\"content\":\"CHUYEN TIEN MUA RAU\"}"
        };
        public Order? Order = new()
        {
            OrderId = 3, OrderCode = "RC-3", OrderType = "Retail", OrderStatus = "Cancelled", BuyerUserId = 7,
            FinalAmount = 175700
        };
        public UserBankAccount? Account;
        public readonly List<Notification> Notifications = [];
        public readonly List<AuditLog> Audits = [];
        public int Saves;

        public Task<bool> IsFinanceStaffAsync(long userId, CancellationToken cancellationToken) => Task.FromResult(Finance);
        public Task<(int Total, IReadOnlyList<PaymentTransaction> Items)> ListAsync(int page, int pageSize,
            CancellationToken cancellationToken) =>
            Task.FromResult<(int, IReadOnlyList<PaymentTransaction>)>(Payment is null ? (0, []) : (1, [Payment]));
        public Task<PaymentTransaction?> FindUnlinkedAsync(long paymentId, CancellationToken cancellationToken) =>
            Task.FromResult(Payment?.PaymentTransactionId == paymentId && Payment.OrderId is null ? Payment : null);
        public Task<Order?> FindOrderAsync(string orderCode, CancellationToken cancellationToken) =>
            Task.FromResult(Order?.OrderCode == orderCode ? Order : null);
        public Task<UserBankAccount?> DefaultAccountAsync(long userId, CancellationToken cancellationToken) =>
            Task.FromResult(Account);
        public void AddNotification(Notification notification) => Notifications.Add(notification);
        public void AddAudit(AuditLog audit) => Audits.Add(audit);
        public Task SaveChangesAsync(CancellationToken cancellationToken) { Saves++; return Task.CompletedTask; }
    }

    private static readonly FakeClock s_clock = new(new DateTimeOffset(2026, 12, 9, 3, 0, 0, TimeSpan.Zero));

    [Fact]
    public async Task Assign_LinksCredit_CreatesFullRefund_AndNotifiesBuyer()
    {
        var repository = new Repository();
        var result = await new UnmatchedTransferService(repository, s_clock)
            .AssignAsync(1, 9, new AssignUnmatchedTransferRequest(" #RC-3 ", "khách gọi tổng đài"), default);

        Assert.True(result.IsSuccess);
        Assert.Equal(3, repository.Payment!.OrderId);
        var refund = Assert.Single(repository.Payment.RefundTransactions);
        Assert.Equal((50000m, "Pending", "transfer-refund:SEPAY-9"), (refund.Amount, refund.RefundStatus, refund.RequestKey));
        Assert.Contains("11/12/2026", refund.Reason); // two working days after Finance linked it
        Assert.Equal(2, repository.Notifications.Count(n => n.UserId == 7));
        Assert.Contains("trang Hoàn tiền", repository.Notifications[0].Content); // no saved account
        Assert.Equal("khách gọi tổng đài", Assert.Single(repository.Audits).Reason);
        Assert.Equal(1, repository.Saves);
    }

    [Fact]
    public async Task Assign_UnknownOrder_IsRejected_WithoutSaving()
    {
        var repository = new Repository();
        var result = await new UnmatchedTransferService(repository, s_clock)
            .AssignAsync(1, 9, new AssignUnmatchedTransferRequest("RC-404", null), default);

        Assert.Equal("VALIDATION", result.Error!.Code);
        Assert.Empty(repository.Payment!.RefundTransactions);
        Assert.Equal(0, repository.Saves);
    }

    [Fact]
    public async Task Assign_AlreadyLinked_IsConflict()
    {
        var repository = new Repository();
        repository.Payment!.OrderId = 5;
        var result = await new UnmatchedTransferService(repository, s_clock)
            .AssignAsync(1, 9, new AssignUnmatchedTransferRequest("RC-3", null), default);
        Assert.Equal("CONFLICT", result.Error!.Code);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("   ")]
    public async Task Assign_WithoutOrderCode_IsValidationError(string? code)
    {
        var result = await new UnmatchedTransferService(new Repository(), s_clock)
            .AssignAsync(1, 9, new AssignUnmatchedTransferRequest(code, null), default);
        Assert.Equal("VALIDATION", result.Error!.Code);
    }

    [Fact]
    public async Task NonFinanceUser_IsForbidden()
    {
        var repository = new Repository { Finance = false };
        var service = new UnmatchedTransferService(repository, s_clock);
        Assert.Equal("FORBIDDEN", (await service.ListAsync(1, 1, default)).Error!.Code);
        Assert.Equal("FORBIDDEN",
            (await service.AssignAsync(1, 9, new AssignUnmatchedTransferRequest("RC-3", null), default)).Error!.Code);
    }

    [Theory]
    [InlineData("{\"content\":\"ABC\"}", "ABC")]
    [InlineData("{\"transaction_content\":\"XYZ\"}", "XYZ")]
    [InlineData("not json", null)]
    [InlineData(null, null)]
    public void TransferContent_ReadsWebhookOrApiPayload(string? payload, string? expected) =>
        Assert.Equal(expected, UnmatchedTransferService.TransferContent(payload));
}
