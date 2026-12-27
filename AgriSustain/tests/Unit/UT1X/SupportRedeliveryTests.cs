using AgriSustain.Application.Common;
using AgriSustain.Application.DTOs.Orders;
using AgriSustain.Application.Interfaces;
using AgriSustain.Application.Services;
using AgriSustain.Domain.Entities;
using Xunit;

namespace AgriSustain.UnitTests.UT1X;

/// <summary>Customer Support follows up a failed delivery: correct the recipient and ask for a new attempt.</summary>
public sealed class SupportRedeliveryTests
{
    private const long Support = 201;

    [Fact]
    public async Task SameRecipient_OnlyAsksForRedelivery_StatusWaitsForTheCarrier()
    {
        var f = new Setup();

        var result = await f.Ask();

        Assert.True(result.IsSuccess, result.Error?.Message);
        Assert.True(result.Value!.Requested);
        Assert.Equal("LY1", Assert.Single(f.Booking.Redeliveries));
        Assert.Empty(f.Booking.Updates);
        Assert.Equal("DeliveryFailed", f.Seller.Status);
        Assert.Contains(f.Fixture.Orders.Notifications, n => n.UserId == 102);
        Assert.Contains(f.Fixture.Orders.Notifications, n => n.UserId == 101);
        Assert.Equal(Support, Assert.Single(f.Fixture.Orders.Audits).PerformedByUserId);
    }

    [Fact]
    public async Task NewRecipient_IsSentToTheCarrierAndSaved()
    {
        var f = new Setup();

        var result = await f.Ask(detail: "12 Lê Lợi");

        Assert.True(result.IsSuccess, result.Error?.Message);
        Assert.True(result.Value!.Requested);
        Assert.Equal(("LY1", "Nguyễn Văn A", "0987654321", "12 Lê Lợi"), Assert.Single(f.Booking.Updates));
        Assert.Single(f.Booking.Redeliveries);
        Assert.Equal("12 Lê Lợi", f.Seller.Order.AddressDetailSnapshot);
    }

    [Fact]
    public async Task RedeliveryRefused_KeepsTheCorrectedRecipient_AndSaysSo()
    {
        var f = new Setup();
        f.Booking.RedeliveryAnswer = new CarrierChangeResult("Kiện chưa về kho", IsRefused: true);

        var result = await f.Ask(detail: "12 Lê Lợi");

        Assert.False(result.Value!.Requested);
        Assert.Contains("Kiện chưa về kho", result.Value.Message);
        Assert.Equal("12 Lê Lợi", f.Seller.Order.AddressDetailSnapshot);
        Assert.DoesNotContain(f.Seller.OrderStatusHistories, h => h.Reason?.Contains("giao lại") == true);
    }

    [Theory]
    [InlineData(true, "CONFLICT")]
    [InlineData(false, "UNAVAILABLE")]
    public async Task RedeliveryFails_WithoutChange_SavesNothing(bool refused, string code)
    {
        var f = new Setup();
        f.Booking.RedeliveryAnswer = new CarrierChangeResult("x", refused);

        Assert.Equal(code, (await f.Ask()).Error!.Code);
        Assert.Empty(f.Fixture.Orders.Audits);
        Assert.Empty(f.Fixture.Orders.Notifications);
    }

    [Fact]
    public async Task RecipientRefused_NothingIsAskedOrSaved()
    {
        var f = new Setup();
        f.Booking.UpdateAnswers["LY1"] = new CarrierChangeResult("x", IsRefused: true);

        Assert.Equal("CONFLICT", (await f.Ask(detail: "12 Lê Lợi")).Error!.Code);
        Assert.Empty(f.Booking.Redeliveries);
        Assert.Equal("Số 5", f.Seller.Order.AddressDetailSnapshot);
    }

    [Fact]
    public async Task BackInShipping_CanStillBeAsked_NeverFailedCannot()
    {
        var f = new Setup();
        f.Seller.Status = "Shipping";
        f.Seller.Shipments.Single().ShipmentStatus = "InTransit";
        Assert.True((await f.Ask()).IsSuccess);

        f.Seller.OrderStatusHistories.Clear();
        Assert.Equal("NOT_FOUND", (await f.Ask()).Error!.Code);
    }

    [Theory]
    [InlineData("ticket")]
    [InlineData("cancelled")]
    [InlineData("noWaybill")]
    public async Task Blocked_IsRefusedAndExplained(string why)
    {
        var f = new Setup();
        var shipment = f.Seller.Shipments.Single();
        switch (why)
        {
            case "ticket":
                f.Seller.DisputeTickets.Add(new DisputeTicket { TicketStatus = "Open" });
                break;
            case "cancelled":
                shipment.ShipmentStatus = "Cancelled";
                break;
            default:
                shipment.TrackingNumber = null;
                break;
        }

        Assert.NotNull((await f.Service.GetFailedDeliveryAsync(501, default)).Value!.BlockedReason);
        Assert.Equal("CONFLICT", (await f.Ask()).Error!.Code);
        Assert.Empty(f.Booking.Redeliveries);
    }

    [Fact]
    public async Task OtherParcelDelivered_OldRecipientOnly()
    {
        var f = new Setup();
        f.Seller.Order.SellerOrders.Add(new SellerOrder
        {
            SellerOrderId = 502, Order = f.Seller.Order, Status = "Delivered"
        });

        Assert.Equal("CONFLICT", (await f.Ask(detail: "12 Lê Lợi")).Error!.Code);
        Assert.True((await f.Ask()).IsSuccess);
    }

    [Theory]
    [InlineData("abc", "Khách hẹn chiều", "detail")]
    [InlineData("Số 5", "", "note")]
    public async Task InvalidField_IsNamed(string detail, string note, string field)
    {
        var error = (await new Setup().Ask(detail, note)).Error!;

        Assert.Equal("VALIDATION", error.Code);
        Assert.Contains(field, error.Fields!.Keys);
    }

    [Fact]
    public async Task OutdatedScreen_IsRefused() =>
        Assert.Equal("CONFLICT", (await new Setup().Ask(version: 0)).Error!.Code);

    private sealed class Setup
    {
        public Setup()
        {
            Service = new OrderFulfillmentService(Fixture.Orders, Fixture.Work, new FulfillmentRules(Fixture.Clock),
                Fixture.Clock, Fixture.Files, Booking);
            Seller.Status = "DeliveryFailed";
            Seller.Shipments.Add(new Shipment { TrackingNumber = "LY1", ShipmentStatus = "Failed" });
            Seller.OrderStatusHistories.Add(new OrderStatusHistory { OldStatus = "Shipping", NewStatus = "DeliveryFailed" });
            Seller.Order.RecipientNameSnapshot = "Nguyễn Văn A";
            Seller.Order.RecipientPhoneSnapshot = "0987654321";
            Seller.Order.AddressDetailSnapshot = "Số 5";
        }

        public CommerceFixture Fixture { get; } = new();

        public FakeBooking Booking { get; } = new(ShipmentBookingResult.Unavailable("x"));

        public OrderFulfillmentService Service { get; }

        public SellerOrder Seller => Fixture.Seller;

        public Task<FeatureResult<RedeliveryResult>> Ask(string detail = "Số 5", string note = "Khách hẹn chiều",
            int? version = null) => Service.RequestRedeliveryAsync(Support, 501, new RedeliveryRequest("Nguyễn Văn A",
                "0987654321", detail, note, version ?? Seller.OrderStatusHistories.Count,
                Guid.NewGuid().ToString("D")), default);
    }
}
