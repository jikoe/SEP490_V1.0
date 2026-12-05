using AgriSustain.Application.DTOs.Orders;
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
}
