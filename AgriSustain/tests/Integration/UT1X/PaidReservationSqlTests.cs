using System.Net.Http.Json;
using AgriSustain.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace AgriSustain.IntegrationTests.UT1X;

// A paid retail order keeps its batch hold: the 15-minute payment window must not block the farm's confirmation.
[Trait("Layer", "SqlIntegration")]
public sealed class PaidReservationSqlTests
{
    private const string ApiKey = "sepay-test-key";

    [CommerceSqlFact, Trait("UseCase", "UC-RC-03")]
    public async Task SePayPayment_ClearsTheCheckoutHoldExpiry()
    {
        await using var f = await CommerceDatabase.Create(new Dictionary<string, string?> { ["Payment:SePay:WebhookApiKey"] = ApiKey });
        var code = $"RC-{Guid.NewGuid():N}";
        await f.Edit(async db =>
        {
            var farmId = await db.SellerOrders.Select(x => x.FarmerProfileId).FirstAsync();
            var order = new Order
            {
                BuyerUserId = f.BuyerId, OrderCode = code, OrderType = "Retail", OrderStatus = "PendingPayment",
                OrderDate = DateTime.UtcNow, ShippingAddress = "Test address", RecipientNameSnapshot = "Buyer",
                RecipientPhoneSnapshot = "0912345678", TotalAmount = 60000, DiscountAmount = 0, DeliveryFee = 0,
                FinalAmount = 60000, CheckoutRequestKey = Guid.NewGuid().ToString("D"),
                ReservationExpiresAt = DateTime.UtcNow.AddMinutes(15), PaymentMethod = "SePay"
            };
            var seller = new SellerOrder
            {
                FarmerProfileId = farmId, SellerOrderCode = code + "-1", Subtotal = 60000, DiscountShare = 0,
                DeliveryFee = 0, FinalAmount = 60000, Status = "PendingPayment"
            };
            var line = new OrderItem
            {
                ProductId = f.ProductId, ProductNameSnapshot = "Tomato", UnitSnapshot = "kg", Quantity = 2,
                UnitPriceSnapshot = 30000, SubTotal = 60000, ItemStatus = "Allocated"
            };
            line.OrderItemBatchAllocations.Add(new OrderItemBatchAllocation
            {
                HarvestBatchId = f.BatchId, AllocationSequence = 1, AllocatedQuantity = 2, AllocationStatus = "Reserved",
                ReservedAt = DateTime.UtcNow, ExpiresAt = DateTime.UtcNow.AddMinutes(15)
            });
            seller.OrderItems.Add(line);
            order.SellerOrders.Add(seller);
            db.Orders.Add(order);
        });

        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/payment/sepay-webhook")
        {
            Content = JsonContent.Create(new
            {
                id = 93001L, gateway = "MBBank", transactionDate = DateTime.UtcNow.AddHours(7).ToString("yyyy-MM-dd HH:mm:ss"),
                accountNumber = "0000499456980", subAccount = "", code = (string?)null,
                content = $"{code.Replace("-", "").ToUpperInvariant()[..18]} FT26306123456789", transferType = "in",
                description = "BankAPINotify", transferAmount = 60000, accumulated = 1_000_000, referenceCode = "FT93001"
            })
        };
        request.Headers.TryAddWithoutValidation("Authorization", $"Apikey {ApiKey}");
        (await f.Client.SendAsync(request)).EnsureSuccessStatusCode();

        await using var check = f.Open();
        var saved = await check.Orders.Include(x => x.SellerOrders).ThenInclude(x => x.OrderItems)
            .ThenInclude(x => x.OrderItemBatchAllocations).SingleAsync(x => x.OrderCode == code);
        Assert.Equal("Pending", saved.OrderStatus);
        var allocation = Assert.Single(saved.SellerOrders.Single().OrderItems.Single().OrderItemBatchAllocations);
        Assert.Equal(("Reserved", (DateTime?)null), (allocation.AllocationStatus, allocation.ExpiresAt));
    }
}
