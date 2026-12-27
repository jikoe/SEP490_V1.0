using AgriSustain.Application.DTOs.Orders;
using AgriSustain.Application.Services.Orders;
using AgriSustain.Domain.Entities;
using Xunit;

namespace AgriSustain.UnitTests.DuIte1;

/// <summary>
/// UC-RC-04 / GBR-33: an order with two farms where one farm ships while the other has not confirmed yet. Each farm
/// ships its own parcel (GBR-14), so the RetailCustomer confirms receipt farm by farm.
/// </summary>
[Trait("UseCase", "UC-RC-04")]
public sealed class MultiFarmReceiptTests
{
    private static readonly DateTime Now = new(2026, 12, 18, 3, 0, 0, DateTimeKind.Utc);

    private static SellerOrder Farm(long id, string status)
    {
        var seller = new SellerOrder { SellerOrderId = id, SellerOrderCode = $"SO-{id}", Status = status };
        seller.OrderItems.Add(new OrderItem
        {
            SellerOrder = seller, OrderItemId = id * 10, ItemStatus = "Active", Quantity = 1
        });
        if (status == "Shipping")
        {
            seller.Shipments.Add(new Shipment { ShipmentStatus = "InTransit", ShippedAt = Now.AddHours(-2) });
        }
        return seller;
    }

    private static Order TwoFarms(string otherStatus, out SellerOrder shipped, out SellerOrder other)
    {
        shipped = Farm(1, "Shipping");
        other = Farm(2, otherStatus);
        return new Order
        {
            OrderId = 7, OrderCode = "RC-7", OrderType = "Retail", OrderStatus = "Shipping",
            SellerOrders = [shipped, other]
        };
    }

    private static OrderDetailDto Detail(Order order) => new(
        order.OrderId, order.OrderCode, Now.AddDays(-1), order.OrderStatus, "SePay", "Standard",
        100000, 0, 0, 100000, "Unit Buyer", "0900000000", "Unit address", null, "Paid", null,
        order.SellerOrders.Select(seller => new SellerOrderGroupDto(
            seller.SellerOrderId, 1, $"Farm {seller.SellerOrderId}", null, seller.SellerOrderCode, seller.Status, 50000,
            [new OrderItemDetailDto(seller.SellerOrderId * 10, 1, "Rau", 1, "kg", 50000, 50000, null, false, [])],
            CanConfirmReceived: OrderTrackingService.CanConfirmReceipt(seller))).ToList(),
        []);

    [Theory(DisplayName = "[UC-RC-04 MF-01] One farm shipping, the other not dispatched: Confirm Received is offered")]
    [InlineData("Pending")]
    [InlineData("Confirmed")]
    [InlineData("ReadyToShip")]
    public void OtherFarmNotDispatched_OffersConfirmReceivedForShippedFarm(string otherStatus)
    {
        var order = TwoFarms(otherStatus, out var shipped, out var other);
        var detail = Detail(order);

        Assert.Contains(OrderActions.ConfirmReceived, OrderTrackingService.ResolveActions(detail, Now));
        Assert.True(detail.SellerOrders.Single(x => x.SellerOrderId == shipped.SellerOrderId).CanConfirmReceived);
        Assert.False(detail.SellerOrders.Single(x => x.SellerOrderId == other.SellerOrderId).CanConfirmReceived);
        Assert.True(OrderTrackingService.CanConfirmReceipt(order));
    }

    [Fact(DisplayName = "[UC-RC-04 MF-02] Confirming the shipped farm completes only that part; the order stays in progress")]
    public void ConfirmShippedFarm_OtherFarmPending_OrderProcessing()
    {
        var order = TwoFarms("Pending", out var shipped, out var other);

        OrderTrackingService.ApplyReceipt(order, [shipped], 10, Now);

        Assert.Equal("Completed", shipped.Status);
        Assert.Equal(Now, shipped.ReceivedAt);
        Assert.Equal("Delivered", shipped.Shipments.Single().ShipmentStatus);
        Assert.Equal("Pending", other.Status);
        Assert.Empty(other.OrderStatusHistories);
        Assert.Equal("Processing", order.OrderStatus);
        Assert.Null(order.CompletedAt);
    }

    [Fact(DisplayName = "[UC-RC-04 MF-03] After the first farm is received, its products can be reviewed")]
    public void FirstFarmReceived_ReviewOffered()
    {
        var order = TwoFarms("Pending", out var shipped, out var other);
        OrderTrackingService.ApplyReceipt(order, [shipped], 10, Now);

        Assert.True(OrderFeedbackRules.CanReview(order, shipped.OrderItems.Single()));
        Assert.False(OrderFeedbackRules.CanReview(order, other.OrderItems.Single()));
        Assert.Contains(OrderActions.Review, OrderTrackingService.ResolveActions(Detail(order), Now));
        Assert.True(OrderFeedbackRules.CanComplain(order, shipped.OrderItems.Single(), Now.AddHours(1)));
    }

    [Fact(DisplayName = "[UC-RC-04 MF-04] The second farm ships and is received: the order becomes Completed")]
    public void SecondFarmReceived_OrderCompleted()
    {
        var order = TwoFarms("Pending", out var shipped, out var other);
        OrderTrackingService.ApplyReceipt(order, [shipped], 10, Now);
        other.Status = "Shipping";
        Application.Services.FulfillmentRules.Aggregate(order);
        Assert.Equal("Shipping", order.OrderStatus);

        OrderTrackingService.ApplyReceipt(order, [other], 10, Now.AddDays(1));

        Assert.Equal("Completed", order.OrderStatus);
        Assert.Equal(Now.AddDays(1), order.CompletedAt);
    }

    [Fact(DisplayName = "[UC-RC-04 MF-05] The other farm is cancelled after the first farm is received: the order is Completed")]
    public void OtherFarmCancelled_OrderCompleted()
    {
        var order = TwoFarms("Pending", out var shipped, out var other);
        OrderTrackingService.ApplyReceipt(order, [shipped], 10, Now);

        other.Status = "Cancelled";
        Application.Services.FulfillmentRules.Aggregate(order);

        Assert.Equal("Completed", order.OrderStatus);
    }

    [Fact(DisplayName = "[UC-RC-04 MF-06] A farm part that has not shipped cannot be confirmed")]
    public void PendingFarm_CannotBeConfirmed()
    {
        var order = TwoFarms("Pending", out _, out var other);

        Assert.False(OrderTrackingService.CanConfirmReceipt(other));
        OrderTrackingService.ApplyReceipt(order, [other], 10, Now);
        Assert.Equal("Pending", other.Status);
        Assert.Equal("Shipping", order.OrderStatus);
    }

    [Fact(DisplayName = "[UC-RC-04 MF-07] A complaint on the other farm does not block confirming the shipped farm")]
    public void ComplaintOnOtherFarm_DoesNotBlockShippedFarm()
    {
        TwoFarms("Shipping", out var shipped, out var other);
        other.DisputeTickets.Add(new DisputeTicket { TicketStatus = DisputeTicket.StatusOpen });

        Assert.False(OrderTrackingService.HasOpenComplaint(shipped));
        Assert.True(OrderTrackingService.HasOpenComplaint(other));
    }
}
