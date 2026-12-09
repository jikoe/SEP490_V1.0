using AgriSustain.Application.DTOs.Orders;
using AgriSustain.Application.Services.PreOrders;
using AgriSustain.Domain.Entities;
using Xunit;

namespace AgriSustain.UnitTests.UT1X;

/// <summary>UC-RC-04 customer cancellation of a retail order (farm part), reusing the farm rejection refund path.</summary>
[Trait("UseCase", "UC-RC-04")]
public sealed class BuyerCancelTests
{
    private static BuyerCancelRequest Ask(string reason = "Đặt nhầm số lượng") => new(reason, Guid.NewGuid().ToString("D"));

    private static CancelRequestDecision Decide(bool approve, string? note = null) =>
        new(approve, note, Guid.NewGuid().ToString("D"));

    [Theory(DisplayName = "[UC-RC-04] Cancel mode by stage")]
    [InlineData("PendingPayment", "PendingPayment", "Unpaid")]
    [InlineData("Pending", "Pending", "Cancel")]
    [InlineData("Processing", "Confirmed", "Request")]
    [InlineData("Processing", "ReadyToShip", "Request")]
    [InlineData("Shipping", "Shipping", null)]
    [InlineData("Delivered", "Delivered", null)]
    public void Mode_ByStage(string orderStatus, string sellerStatus, string? expected)
    {
        var order = new Order { OrderType = "Retail", OrderStatus = orderStatus };
        var seller = new SellerOrder { Status = sellerStatus, Order = order };
        Assert.Equal(expected, RetailCancelRules.Mode(order, seller));
    }

    [Fact(DisplayName = "[UC-RC-04] Pre-orders and declined requests have no cancel button here")]
    public void Mode_PreOrderAndDeclined_None()
    {
        var preOrder = new Order { OrderType = "PreOrder", IsPreOrder = true, OrderStatus = "Pending" };
        Assert.Null(RetailCancelRules.Mode(preOrder, new SellerOrder { Status = "Pending" }));
        var order = new Order { OrderType = "Retail", OrderStatus = "Processing" };
        Assert.Null(RetailCancelRules.Mode(order,
            new SellerOrder { Status = "Confirmed", CancelRequestStatus = SellerOrder.CancelDeclined }));
    }

    [Fact(DisplayName = "[UC-RC-04] Paid, not confirmed: cancelled at once with a full refund request")]
    public async Task Cancel_PaidNotConfirmed_RefundsAndReleases()
    {
        var f = new CommerceFixture();
        var result = await f.OrderService.BuyerCancelAsync(102, 501, Ask(), default);

        Assert.True(result.IsSuccess, result.Error?.Message);
        Assert.Equal("Cancelled", result.Value!.Outcome);
        Assert.Equal("Cancelled", f.Seller.Status);
        Assert.Equal(0, f.Batch.ReservedQuantity);
        Assert.Equal(150000, Assert.Single(f.Orders.SavedRefunds).Amount);
        Assert.Contains(f.Orders.Notifications, n => n.UserId == f.Seller.FarmerProfile.UserId);
    }

    [Fact(DisplayName = "[UC-RC-04] Multi-farm retail order: cancelling one farm refunds that farm's own amount")]
    public async Task Cancel_MultiFarmOrder_RefundsThatFarmShare()
    {
        var f = new CommerceFixture();
        var parent = f.Seller.Order;
        parent.SellerOrders.Add(new SellerOrder
        {
            SellerOrderId = 502, OrderId = parent.OrderId, Order = parent, SellerOrderCode = "SO-2",
            FarmerProfileId = 2, Status = "Pending", Subtotal = 100000, FinalAmount = 100000
        });
        parent.PaymentTransactions.Single().Amount = 250000;
        parent.FinalAmount = 250000;

        var result = await f.OrderService.BuyerCancelAsync(102, 501, Ask(), default);

        Assert.True(result.IsSuccess, result.Error?.Message);
        Assert.Equal(150000, Assert.Single(f.Orders.SavedRefunds).Amount);
        Assert.Equal(("Cancelled", "Pending"), (f.Seller.Status, parent.SellerOrders.Single(x => x.SellerOrderId == 502).Status));
    }

    [Fact(DisplayName = "[UC-FAR-06] Multi-farm retail order: farm rejection refunds that farm's own amount")]
    public async Task Reject_MultiFarmOrder_RefundsThatFarmShare()
    {
        var f = new CommerceFixture();
        var parent = f.Seller.Order;
        parent.SellerOrders.Add(new SellerOrder
        {
            SellerOrderId = 502, OrderId = parent.OrderId, Order = parent, SellerOrderCode = "SO-2",
            FarmerProfileId = 2, Status = "Pending", Subtotal = 100000, FinalAmount = 100000
        });
        parent.PaymentTransactions.Single().Amount = 250000;

        var result = await f.OrderService.ActAsync(101, 501, "reject", f.Action(explanation: "Hết hàng tươi trong ngày"), default);

        Assert.True(result.IsSuccess, result.Error?.Message);
        Assert.Equal(150000, Assert.Single(f.Orders.SavedRefunds).Amount);
    }

    [Fact(DisplayName = "[UC-RC-04] Confirmed: a request the farm approves, then refund")]
    public async Task Request_ThenApprove_Refunds()
    {
        var f = new CommerceFixture();
        f.Seller.Status = "Confirmed";

        var asked = await f.OrderService.BuyerCancelAsync(102, 501, Ask(), default);
        Assert.Equal("Requested", asked.Value!.Outcome);
        Assert.Equal(("Confirmed", SellerOrder.CancelRequested), (f.Seller.Status, f.Seller.CancelRequestStatus));

        var approved = await f.OrderService.RespondCancelRequestAsync(101, 501, Decide(true), default);
        Assert.True(approved.IsSuccess, approved.Error?.Message);
        Assert.Equal(("Cancelled", SellerOrder.CancelApproved), (f.Seller.Status, f.Seller.CancelRequestStatus));
        Assert.Single(f.Orders.SavedRefunds);
    }

    [Fact(DisplayName = "[UC-RC-04] Confirmed: the farm declines with a reason, the order goes on")]
    public async Task Request_ThenDecline_Continues()
    {
        var f = new CommerceFixture();
        f.Seller.Status = "Confirmed";
        await f.OrderService.BuyerCancelAsync(102, 501, Ask(), default);

        var noReason = await f.OrderService.RespondCancelRequestAsync(101, 501, Decide(false), default);
        var declined = await f.OrderService.RespondCancelRequestAsync(101, 501, Decide(false, "Hàng đã đóng gói"), default);
        var again = await f.OrderService.BuyerCancelAsync(102, 501, Ask(), default);

        Assert.False(noReason.IsSuccess);
        Assert.True(declined.IsSuccess, declined.Error?.Message);
        Assert.Equal(("Confirmed", SellerOrder.CancelDeclined), (f.Seller.Status, f.Seller.CancelRequestStatus));
        Assert.Empty(f.Orders.SavedRefunds);
        Assert.False(again.IsSuccess);
    }

    [Fact(DisplayName = "[UC-RC-04] Handing the order to delivery declines a pending request")]
    public async Task Dispatch_DeclinesPendingRequest()
    {
        var f = new CommerceFixture();
        f.Seller.Status = "ReadyToShip";
        await f.OrderService.BuyerCancelAsync(102, 501, Ask(), default);

        var dispatched = await f.OrderService.ActAsync(101, 501, "dispatch", f.Action(), default);

        Assert.True(dispatched.IsSuccess, dispatched.Error?.Message);
        Assert.Equal(SellerOrder.CancelDeclined, f.Seller.CancelRequestStatus);
    }

    [Fact(DisplayName = "[UC-RC-04] Shipping or another customer's order cannot be cancelled")]
    public async Task Cancel_ShippingOrForeign_Refused()
    {
        var f = new CommerceFixture();
        f.Seller.Status = "Shipping";
        f.Seller.Order.OrderStatus = "Shipping";

        var shipping = await f.OrderService.BuyerCancelAsync(102, 501, Ask(), default);
        var foreign = await f.OrderService.BuyerCancelAsync(999, 501, Ask(), default);
        var noReason = await f.OrderService.BuyerCancelAsync(102, 501, Ask(""), default);

        Assert.Equal("CONFLICT", shipping.Error!.Code);
        Assert.Equal("NOT_FOUND", foreign.Error!.Code);
        Assert.Equal("VALIDATION", noReason.Error!.Code);
    }

    /// <summary>The fixture order as an allocated pre-order (5 kg × 30,000 + 20,000 delivery, Ready to Ship).</summary>
    private static PreOrderCampaign AsAllocatedPreOrder(CommerceFixture f, int deliveryToOffsetDays = 1)
    {
        var today = DateOnly.FromDateTime(f.Clock.Now.AddHours(7).DateTime);
        var parent = f.Seller.Order;
        parent.OrderType = "PreOrder";
        parent.IsPreOrder = true;
        parent.OrderDate = f.Clock.Now.AddDays(-10).UtcDateTime;
        parent.DeliveryFee = 20000;
        parent.FinalAmount = 170000;
        var payment = parent.PaymentTransactions.Single();
        payment.Amount = 170000;
        payment.PaidAt = parent.OrderDate;
        f.Seller.Status = "ReadyToShip";
        var campaign = new PreOrderCampaign
        {
            PreOrderCampaignId = 9, CampaignName = "Đặt trước Tomato", Status = PreOrderRules.Fulfilling,
            StartDate = f.Clock.Now.AddDays(-20).UtcDateTime, EndDate = f.Clock.Now.AddDays(-5).UtcDateTime,
            DeliveryFrom = today.AddDays(deliveryToOffsetDays - 2), DeliveryTo = today.AddDays(deliveryToOffsetDays),
            CommittedYield = 5, Product = f.Product
        };
        f.Line.PreOrderReservation = new PreOrderReservation
        {
            Quantity = 5, ReservationStatus = PreOrderAllocation.ReservationAllocated,
            PreOrderCampaignId = 9, PreOrderCampaign = campaign, OrderItem = f.Line
        };
        f.Batch.PreOrderCampaignId = 9;
        return campaign;
    }

    [Fact(DisplayName = "[UC-RC-09] Allocated pre-order: request mode; waiting for harvest: none here")]
    public void Mode_PreOrder_ReadyToShipOnly()
    {
        var f = new CommerceFixture();
        AsAllocatedPreOrder(f);
        Assert.Equal(RetailCancelRules.PreOrderRequest, RetailCancelRules.Mode(f.Seller.Order, f.Seller));
        f.Seller.Status = "AwaitingHarvest";
        Assert.Null(RetailCancelRules.Mode(f.Seller.Order, f.Seller));
        f.Seller.Status = "Shipping";
        Assert.Null(RetailCancelRules.Mode(f.Seller.Order, f.Seller));
    }

    [Fact(DisplayName = "[UC-RC-09] Allocated pre-order: farm approves, 90% goods + delivery refunded, goods back to the hold")]
    public async Task PreOrderRequest_Approve_Refunds90AndReturnsToHold()
    {
        var f = new CommerceFixture();
        var campaign = AsAllocatedPreOrder(f);

        var asked = await f.OrderService.BuyerCancelAsync(102, 501, Ask(), default);
        Assert.True(asked.IsSuccess, asked.Error?.Message);
        Assert.Equal("Requested", asked.Value!.Outcome);
        Assert.Contains("90%", asked.Value.Message);
        Assert.Equal(("ReadyToShip", SellerOrder.CancelRequested), (f.Seller.Status, f.Seller.CancelRequestStatus));

        var approved = await f.OrderService.RespondCancelRequestAsync(101, 501, Decide(true), default);

        Assert.True(approved.IsSuccess, approved.Error?.Message);
        Assert.Equal(("Cancelled", "Cancelled", SellerOrder.CancelApproved),
            (f.Seller.Status, f.Seller.Order.OrderStatus, f.Seller.CancelRequestStatus));
        Assert.Equal((0m, 5m, 20m), (f.Batch.ReservedQuantity, f.Batch.PreOrderHeldQuantity, f.Batch.AvailableQuantity));
        Assert.Equal(0, campaign.CommittedYield);
        Assert.Equal(PreOrderRules.ReservationCancelled, f.Line.PreOrderReservation!.ReservationStatus);
        var refund = Assert.Single(f.Seller.Order.PaymentTransactions.Single().RefundTransactions);
        Assert.Equal(135000 + 20000, refund.Amount);
        Assert.Empty(f.Orders.SavedRefunds);
    }

    [Fact(DisplayName = "[UC-RC-09] Allocated pre-order already late: approval refunds 100%")]
    public async Task PreOrderRequest_Late_Refunds100()
    {
        var f = new CommerceFixture();
        AsAllocatedPreOrder(f, deliveryToOffsetDays: -1);
        await f.OrderService.BuyerCancelAsync(102, 501, Ask(), default);

        var approved = await f.OrderService.RespondCancelRequestAsync(101, 501, Decide(true), default);

        Assert.True(approved.IsSuccess, approved.Error?.Message);
        Assert.Equal(170000, Assert.Single(f.Seller.Order.PaymentTransactions.Single().RefundTransactions).Amount);
    }

    [Fact(DisplayName = "[UC-RC-09] Allocated pre-order: farm declines, the order stays Ready to Ship")]
    public async Task PreOrderRequest_Decline_Continues()
    {
        var f = new CommerceFixture();
        AsAllocatedPreOrder(f);
        await f.OrderService.BuyerCancelAsync(102, 501, Ask(), default);

        var declined = await f.OrderService.RespondCancelRequestAsync(101, 501, Decide(false, "Hàng đã đóng gói"), default);

        Assert.True(declined.IsSuccess, declined.Error?.Message);
        Assert.Equal(("ReadyToShip", SellerOrder.CancelDeclined), (f.Seller.Status, f.Seller.CancelRequestStatus));
        Assert.Equal((5m, 0m), (f.Batch.ReservedQuantity, f.Batch.PreOrderHeldQuantity));
        Assert.Null(RetailCancelRules.Mode(f.Seller.Order, f.Seller));
    }
}
