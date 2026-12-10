using System.Net;
using System.Net.Http.Json;
using AgriSustain.Application.DTOs.Orders;
using AgriSustain.Application.Services;
using AgriSustain.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AgriSustain.IntegrationTests.UT1X;

/// <summary>UC-FAR-06 AF6 (BR-CN-01..03), AF7 (GBR-38 48h confirm deadline), AF8 (GBR-39 48h dispatch deadline).</summary>
[Trait("UseCase", "UC-FAR-06")]
public sealed class OrderCancelAndDeadlineSqlTests
{
    [CommerceSqlFact, Trait("CaseId", "IT-FAR-06-CN-001")]
    public async Task CancelRequest_FarmerApproves_CancelsReleasesStockAndQueuesFullRefund()
    {
        await using var f = await CommerceDatabase.Create();
        // Confirm order first so customer cancel creates a Pending request for the Farmer
        using (var confirmed = await f.Farmer().PostAsJsonAsync($"api/farmer/orders/{f.SellerId}/confirm", await f.Action()))
            Assert.Equal(HttpStatusCode.OK, confirmed.StatusCode);

        using (var requested = await f.Buyer().PostAsJsonAsync($"api/orders/seller-orders/{f.SellerId}/cancel",
            new BuyerCancelRequest("Đổi kế hoạch nhận hàng", Guid.NewGuid().ToString("D"))))
            Assert.Equal(HttpStatusCode.OK, requested.StatusCode);

        using (var approved = await f.Farmer().PostAsJsonAsync($"api/farmer/orders/{f.SellerId}/cancel-request",
            new CancelRequestDecision(true, null, Guid.NewGuid().ToString("D"))))
            Assert.Equal(HttpStatusCode.OK, approved.StatusCode);

        await using var db = f.Open();
        var seller = await db.SellerOrders.SingleAsync(x => x.SellerOrderId == f.SellerId);
        Assert.Equal("Cancelled", seller.Status);
        Assert.Equal(SellerOrder.CancelApproved, seller.CancelRequestStatus);
        Assert.Equal(0, (await db.HarvestBatches.SingleAsync(b => b.HarvestBatchId == f.BatchId)).ReservedQuantity);
        var refund = await db.RefundTransactions.SingleAsync(r => r.RequestKey.StartsWith($"farmer-reject:{f.SellerId}:"));
        Assert.Equal(160000m, refund.Amount);
        Assert.Equal("Pending", refund.RefundStatus);
    }

    [CommerceSqlFact, Trait("CaseId", "IT-FAR-06-CN-002")]
    public async Task CancelRequest_FarmerDeclinesOrDispatches_OrderContinuesAndDeclinesRequest()
    {
        await using var f = await CommerceDatabase.Create();
        using (var confirmed = await f.Farmer().PostAsJsonAsync($"api/farmer/orders/{f.SellerId}/confirm", await f.Action()))
            Assert.Equal(HttpStatusCode.OK, confirmed.StatusCode);
        using (var ready = await f.Farmer().PostAsJsonAsync($"api/farmer/orders/{f.SellerId}/ready", await f.Action()))
            Assert.Equal(HttpStatusCode.OK, ready.StatusCode);

        using (var requested = await f.Buyer().PostAsJsonAsync($"api/orders/seller-orders/{f.SellerId}/cancel",
            new BuyerCancelRequest("Muốn đổi sản phẩm khác", Guid.NewGuid().ToString("D"))))
            Assert.Equal(HttpStatusCode.OK, requested.StatusCode);

        // Blank decline reason rejected with 400
        using (var blankDecline = await f.Farmer().PostAsJsonAsync($"api/farmer/orders/{f.SellerId}/cancel-request",
            new CancelRequestDecision(false, "   ", Guid.NewGuid().ToString("D"))))
            Assert.Equal(HttpStatusCode.BadRequest, blankDecline.StatusCode);

        // Starting simulated shipping automatically declines the pending cancel request (BR-CN-02)
        using (var shipped = await f.Farmer().PostAsJsonAsync($"api/farmer/orders/{f.SellerId}/start-shipping", await f.Action()))
            Assert.Equal(HttpStatusCode.OK, shipped.StatusCode);

        await using var db = f.Open();
        var seller = await db.SellerOrders.SingleAsync(x => x.SellerOrderId == f.SellerId);
        Assert.Equal("Shipping", seller.Status);
        Assert.Equal(SellerOrder.CancelDeclined, seller.CancelRequestStatus);
        Assert.Empty(await db.RefundTransactions.ToListAsync());
    }

    [CommerceSqlFact, Trait("CaseId", "IT-FAR-06-CN-003")]
    public async Task CancelRequest_UnansweredAfter24Hours_AutoApprovesWithFullRefund()
    {
        await using var f = await CommerceDatabase.Create();
        using (var confirmed = await f.Farmer().PostAsJsonAsync($"api/farmer/orders/{f.SellerId}/confirm", await f.Action()))
            Assert.Equal(HttpStatusCode.OK, confirmed.StatusCode);
        using (var requested = await f.Buyer().PostAsJsonAsync($"api/orders/seller-orders/{f.SellerId}/cancel",
            new BuyerCancelRequest("Cần hủy gấp", Guid.NewGuid().ToString("D"))))
            Assert.Equal(HttpStatusCode.OK, requested.StatusCode);

        // Move CancelRequestedAt back by 25 hours so the 24h timeout triggers
        await f.Edit(async db =>
        {
            var s = await db.SellerOrders.SingleAsync(x => x.SellerOrderId == f.SellerId);
            s.CancelRequestedAt = f.Clock.GetUtcNow().UtcDateTime.AddHours(-25);
        });

        await using (var scope = f.Host.Services.CreateAsyncScope())
        {
            var svc = scope.ServiceProvider.GetRequiredService<OrderFulfillmentService>();
            var first = await svc.EnforceCancelRequestTimeoutAsync(f.SellerId, default);
            var second = await svc.EnforceCancelRequestTimeoutAsync(f.SellerId, default);
            Assert.Equal(OrderFulfillmentService.DeadlineOutcome.Cancelled, first);
            Assert.Equal(OrderFulfillmentService.DeadlineOutcome.None, second);
        }

        await using var verify = f.Open();
        var seller = await verify.SellerOrders.SingleAsync(x => x.SellerOrderId == f.SellerId);
        Assert.Equal("Cancelled", seller.Status);
        Assert.Equal(SellerOrder.CancelApproved, seller.CancelRequestStatus);
        Assert.Equal(1, await verify.RefundTransactions.CountAsync(r => r.RequestKey.StartsWith($"farmer-reject:{f.SellerId}:")));
    }

    [CommerceSqlFact, Trait("CaseId", "IT-FAR-06-DL-001")]
    public async Task ConfirmDeadline_48HoursPassed_SystemCancelsAndQueuesRefundOnce()
    {
        await using var f = await CommerceDatabase.Create();
        await f.Edit(async db =>
        {
            var pay = await db.PaymentTransactions.SingleAsync();
            pay.PaidAt = f.Clock.GetUtcNow().UtcDateTime.AddHours(-49);
            pay.RequestedAt = pay.PaidAt.Value.AddMinutes(-5);
        });

        await using (var scope = f.Host.Services.CreateAsyncScope())
        {
            var svc = scope.ServiceProvider.GetRequiredService<OrderFulfillmentService>();
            var first = await svc.EnforceConfirmDeadlineAsync(f.SellerId, default);
            var second = await svc.EnforceConfirmDeadlineAsync(f.SellerId, default);
            Assert.Equal(OrderFulfillmentService.ConfirmDeadlineOutcome.Cancelled, first);
            Assert.Equal(OrderFulfillmentService.ConfirmDeadlineOutcome.None, second);
        }

        await using var verify = f.Open();
        Assert.Equal("Cancelled", (await verify.SellerOrders.SingleAsync(x => x.SellerOrderId == f.SellerId)).Status);
        Assert.Equal(0, (await verify.HarvestBatches.SingleAsync(b => b.HarvestBatchId == f.BatchId)).ReservedQuantity);
        Assert.Equal(1, await verify.RefundTransactions.CountAsync(r => r.RequestKey.StartsWith($"farmer-reject:{f.SellerId}:")));
    }

    [CommerceSqlFact, Trait("CaseId", "IT-FAR-06-DL-002")]
    public async Task DispatchDeadline_48HoursPassed_SystemCancelsApprovesPendingCancelAndQueuesRefundOnce()
    {
        await using var f = await CommerceDatabase.Create();
        using (var confirmed = await f.Farmer().PostAsJsonAsync($"api/farmer/orders/{f.SellerId}/confirm", await f.Action()))
            Assert.Equal(HttpStatusCode.OK, confirmed.StatusCode);
        using (var requested = await f.Buyer().PostAsJsonAsync($"api/orders/seller-orders/{f.SellerId}/cancel",
            new BuyerCancelRequest("Chờ giao quá lâu", Guid.NewGuid().ToString("D"))))
            Assert.Equal(HttpStatusCode.OK, requested.StatusCode);

        await f.Edit(async db =>
        {
            var hist = await db.OrderStatusHistories.Where(h => h.SellerOrderId == f.SellerId && h.NewStatus == "Confirmed")
                .OrderBy(h => h.OrderStatusHistoryId).FirstAsync();
            hist.OccurredAt = f.Clock.GetUtcNow().UtcDateTime.AddHours(-49);
        });

        await using (var scope = f.Host.Services.CreateAsyncScope())
        {
            var svc = scope.ServiceProvider.GetRequiredService<OrderFulfillmentService>();
            var first = await svc.EnforceDispatchDeadlineAsync(f.SellerId, default);
            var second = await svc.EnforceDispatchDeadlineAsync(f.SellerId, default);
            Assert.Equal(OrderFulfillmentService.DeadlineOutcome.Cancelled, first);
            Assert.Equal(OrderFulfillmentService.DeadlineOutcome.None, second);
        }

        await using var verify = f.Open();
        var seller = await verify.SellerOrders.SingleAsync(x => x.SellerOrderId == f.SellerId);
        Assert.Equal("Cancelled", seller.Status);
        Assert.Equal(SellerOrder.CancelApproved, seller.CancelRequestStatus);
        Assert.Equal(1, await verify.RefundTransactions.CountAsync(r => r.RequestKey.StartsWith($"farmer-reject:{f.SellerId}:")));
    }
}
