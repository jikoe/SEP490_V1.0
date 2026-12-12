using AgriSustain.Application.Services;
using AgriSustain.Domain.Entities;
using Xunit;

namespace AgriSustain.UnitTests.UT1X;

/// <summary>
/// GBR-33: the parent order has no Delivered status. Once every farm's part that was not cancelled is finished, the
/// parent order is Completed, so the Review action of UC-RC-04 / UC-RC-05 is offered.
/// </summary>
[Trait("UseCase", "UC-RC-04")]
public sealed class FulfillmentRulesAggregateTests
{
    private static readonly DateTime Received = new(2026, 12, 9, 3, 0, 0, DateTimeKind.Utc);

    private static Order Parent(params (string Status, DateTime? ReceivedAt)[] parts)
    {
        var order = new Order { OrderStatus = "Shipping" };
        foreach (var (status, receivedAt) in parts)
        {
            order.SellerOrders.Add(new SellerOrder { Status = status, ReceivedAt = receivedAt });
        }
        return order;
    }

    [Fact, Trait("CaseId", "UT-RC-04-AG-101")]
    public void CompletedPartAndCancelledPart_MakeOrderCompleted()
    {
        var order = Parent(("Completed", Received), ("Cancelled", null));

        FulfillmentRules.Aggregate(order);

        Assert.Equal("Completed", order.OrderStatus);
        Assert.Equal(Received, order.CompletedAt);
    }

    [Theory, Trait("CaseId", "UT-RC-04-AG-102")]
    [InlineData("Delivered")]
    [InlineData("Received")]
    public void LegacyDeliveredOrReceivedParts_NeverLeaveOrderDelivered(string legacyStatus)
    {
        var order = Parent((legacyStatus, Received), ("Completed", Received.AddHours(-2)));

        FulfillmentRules.Aggregate(order);

        Assert.Equal("Completed", order.OrderStatus);
        Assert.NotEqual("Delivered", order.OrderStatus);
    }

    [Fact, Trait("CaseId", "UT-RC-04-AG-103")]
    public void ExistingCompletedAt_IsKept()
    {
        var earlier = Received.AddDays(-1);
        var order = Parent(("Completed", Received), ("Rejected", null));
        order.CompletedAt = earlier;

        FulfillmentRules.Aggregate(order);

        Assert.Equal(earlier, order.CompletedAt);
    }

    [Theory, Trait("CaseId", "UT-RC-04-AG-104")]
    [InlineData("Cancelled", "Cancelled", "Cancelled")]
    [InlineData("Completed", "Shipping", "Shipping")]
    [InlineData("Completed", "Confirmed", "Processing")]
    public void OtherMixes_KeepTheirStatus(string first, string second, string expected)
    {
        var order = Parent((first, null), (second, null));

        FulfillmentRules.Aggregate(order);

        Assert.Equal(expected, order.OrderStatus);
    }
}
