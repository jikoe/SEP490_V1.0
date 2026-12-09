using System.Net;
using System.Net.Http.Json;
using AgriSustain.Application.Services.Refunds;
using AgriSustain.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace AgriSustain.IntegrationTests.UT1X;

// GBR-37: a SePay credit that cannot pay its retail order is refunded in full (UC-RC-03 AF3, AF8; UC-FIN-03).
[Trait("Layer", "SqlIntegration")]
public sealed class TransferErrorRefundSqlTests
{
    private const string ApiKey = "sepay-test-key";
    private static readonly Dictionary<string, string?> Settings = new()
    {
        ["Payment:SePay:WebhookApiKey"] = ApiKey,
        ["Refunds:TransferErrorWorkingDays"] = "2"
    };

    private static async Task<(CommerceDatabase Db, string OrderCode, long FinanceId)> Arrange(
        DateTime? reservationExpiresAt = null, string status = "PendingPayment")
    {
        var f = await CommerceDatabase.Create(Settings);
        var code = $"RC-{Guid.NewGuid():N}";
        long financeId = 0;
        await f.Edit(async db =>
        {
            var finance = new User
            {
                Username = "finance", Email = "finance@example.test", FullName = "finance", PasswordHash = "test-only",
                Role = "FinanceStaff", Status = "Active", IsEmailVerified = true, CreatedAt = DateTime.UtcNow
            };
            db.Users.Add(finance);
            var farmId = await db.SellerOrders.Select(x => x.FarmerProfileId).FirstAsync();
            var order = new Order
            {
                BuyerUserId = f.BuyerId, OrderCode = code, OrderType = "Retail", OrderStatus = status,
                OrderDate = DateTime.UtcNow, ShippingAddress = "Test address", RecipientNameSnapshot = "Buyer",
                RecipientPhoneSnapshot = "0912345678", TotalAmount = 175700, DiscountAmount = 0,
                DeliveryFee = 0, FinalAmount = 175700, CheckoutRequestKey = Guid.NewGuid().ToString("D"),
                ReservationExpiresAt = reservationExpiresAt ?? DateTime.UtcNow.AddMinutes(15), PaymentMethod = "SePay"
            };
            order.SellerOrders.Add(new SellerOrder
            {
                FarmerProfileId = farmId, SellerOrderCode = code + "-1", Subtotal = 175700,
                DiscountShare = 0, DeliveryFee = 0, FinalAmount = 175700, Status = status
            });
            db.Orders.Add(order);
            await db.SaveChangesAsync();
            financeId = finance.UserId;
        });
        return (f, code, financeId);
    }

    // Friday 04/12/2026 13:45 Vietnam time: two working days later is Tuesday 08/12/2026.
    private static object Webhook(string? orderCode, decimal amount, long id) => new
    {
        id, gateway = "MBBank", transactionDate = "2026-12-04 13:45:10", accountNumber = "0000499456980",
        subAccount = "", code = (string?)null,
        content = orderCode is null ? "CHUYEN TIEN MUA RAU" : $"{orderCode.Replace("-", "").ToUpperInvariant()[..18]} FT26306",
        transferType = "in", description = "BankAPINotify NGUYEN VAN A chuyen tien", transferAmount = amount,
        accumulated = 1_000_000, referenceCode = $"FT{id}"
    };

    private static async Task Send(HttpClient client, object body)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/payment/sepay-webhook")
        {
            Content = JsonContent.Create(body)
        };
        request.Headers.TryAddWithoutValidation("Authorization", $"Apikey {ApiKey}");
        var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [CommerceSqlFact, Trait("UseCase", "UC-RC-03")]
    public async Task UnderpaidTransfer_CreatesFullRefund_AndNotifiesBuyerAndFinance()
    {
        var (f, code, financeId) = await Arrange();
        await using var _ = f;

        await Send(f.Client, Webhook(code, 100000, 93001));
        await Send(f.Client, Webhook(code, 100000, 93001)); // SePay retry: no second refund

        await using var db = f.Open();
        var order = await db.Orders.Include(x => x.PaymentTransactions).ThenInclude(p => p.RefundTransactions)
            .SingleAsync(x => x.OrderCode == code);
        Assert.Equal("PendingPayment", order.OrderStatus);
        var payment = Assert.Single(order.PaymentTransactions);
        var refund = Assert.Single(payment.RefundTransactions);
        Assert.Equal(("Pending", 100000m, "transfer-refund:SEPAY-93001"),
            (refund.RefundStatus, refund.Amount, refund.RequestKey));
        Assert.StartsWith("TRF", refund.RefundCode);
        Assert.Equal("0123456789", refund.ReceiverAccountNumber); // the buyer's default account
        Assert.Contains("không khớp tổng đơn", refund.Reason);
        Assert.Contains("08/12/2026", refund.Reason);
        var notices = await db.Notifications.Where(n => n.NotificationType == "RefundEmail").ToListAsync();
        Assert.Equal(2, notices.Count(n => n.UserId == f.BuyerId));
        Assert.Equal(2, notices.Count(n => n.UserId == financeId));
        Assert.Contains(notices, n => n.UserId == f.BuyerId && n.DeliveryChannel == "Email"
            && n.DeliveryStatus == "Pending" && n.Content.Contains("08/12/2026"));
    }

    [CommerceSqlFact, Trait("UseCase", "UC-RC-03")]
    public async Task UnderpaidThenExactTransfer_PaysOrder_AndKeepsTheRefundOfTheFirst()
    {
        var (f, code, _) = await Arrange();
        await using var _ = f;

        await Send(f.Client, Webhook(code, 100000, 93002));
        await Send(f.Client, Webhook(code, 175700, 93003));

        await using var db = f.Open();
        var order = await db.Orders.Include(x => x.PaymentTransactions).ThenInclude(p => p.RefundTransactions)
            .SingleAsync(x => x.OrderCode == code);
        Assert.Equal("Pending", order.OrderStatus);
        Assert.Single(order.PaymentTransactions.SelectMany(p => p.RefundTransactions));
        Assert.Empty(order.PaymentTransactions.Single(p => p.TransactionCode == "SEPAY-93003").RefundTransactions);
    }

    [CommerceSqlFact, Trait("UseCase", "UC-RC-03")]
    public async Task LateTransfer_AfterReservationExpired_IsRefundedInFull()
    {
        var (f, code, _) = await Arrange(new DateTime(2026, 12, 4, 6, 0, 0, DateTimeKind.Utc));
        await using var _ = f;

        await Send(f.Client, Webhook(code, 175700, 93004));

        await using var db = f.Open();
        var refund = await db.RefundTransactions.SingleAsync();
        Assert.Equal(175700m, refund.Amount);
        Assert.Contains("hết hạn giữ hàng", refund.Reason);
        Assert.Equal("PendingPayment", (await db.Orders.SingleAsync(x => x.OrderCode == code)).OrderStatus);
    }

    [CommerceSqlFact, Trait("UseCase", "UC-RC-03")]
    public async Task SecondTransfer_ForPaidOrder_IsRefundedAsOverpayment()
    {
        var (f, code, _) = await Arrange();
        await using var _ = f;

        await Send(f.Client, Webhook(code, 175700, 93005));
        await Send(f.Client, Webhook(code, 175700, 93006));

        await using var db = f.Open();
        var refund = await db.RefundTransactions.Include(r => r.PaymentTransaction).SingleAsync();
        Assert.Equal("SEPAY-93006", refund.PaymentTransaction.TransactionCode);
        Assert.Contains("đã được thanh toán trước đó", refund.Reason);
    }

    [CommerceSqlFact, Trait("UseCase", "UC-RC-03")]
    public async Task FractionalAmount_IsStillRefundedInFull()
    {
        var (f, code, financeId) = await Arrange();
        await using var _ = f;

        await Send(f.Client, Webhook(code, 100000.50m, 93008));

        await using var db = f.Open();
        var refund = await db.RefundTransactions.SingleAsync();
        Assert.Equal(100000.50m, refund.Amount);
        Assert.Equal(2, await db.Notifications.CountAsync(n => n.UserId == financeId));
    }

    [CommerceSqlFact, Trait("UseCase", "UC-RC-03")]
    public async Task TransferNamingNoOrder_NotifiesFinanceOnly_WithoutRefund()
    {
        var (f, _, financeId) = await Arrange();
        await using var _ = f;

        await Send(f.Client, Webhook(null, 50000, 93007));

        await using var db = f.Open();
        Assert.Empty(await db.RefundTransactions.ToListAsync());
        var payment = await db.PaymentTransactions.SingleAsync(p => p.TransactionCode == "SEPAY-93007");
        Assert.Equal(("Unmatched", (long?)null), (payment.PaymentStatus, payment.OrderId));
        var notices = await db.Notifications.Where(n => n.NotificationType == "RefundEmail").ToListAsync();
        Assert.All(notices, n => Assert.Equal(financeId, n.UserId));
        Assert.Equal(2, notices.Count);
        Assert.Contains("CHUYEN TIEN MUA RAU", notices[0].Content);
    }
}
