using System.Net;
using System.Text;
using AgriSustain.Application.Interfaces;
using AgriSustain.Domain.Entities;
using AgriSustain.Infrastructure.Shipping;
using AgriSustain.UnitTests.UT1X;
using Microsoft.Extensions.Options;
using Xunit;

namespace AgriSustain.UnitTests;

/// <summary>Goship delivery status → seller order (delivered, failed, returned, cancelled, lost).</summary>
public sealed class CarrierStatusSyncTests
{
    private const string Code = "GS6A9N9PVL";

    [Theory(DisplayName = "Goship status codes map to what they mean for the order")]
    [InlineData(900, "", CarrierDeliveryState.Waiting)]
    [InlineData(901, "", CarrierDeliveryState.Waiting)]
    [InlineData(904, "", CarrierDeliveryState.Moving)]
    [InlineData(905, "905", CarrierDeliveryState.Delivered)]
    [InlineData(906, "", CarrierDeliveryState.Failed)]
    [InlineData(907, "906", CarrierDeliveryState.Returned)]
    [InlineData(908, "", CarrierDeliveryState.Returned)]
    [InlineData(913, "905", CarrierDeliveryState.Delivered)]
    [InlineData(913, "906,908", CarrierDeliveryState.Returned)]
    [InlineData(913, "", CarrierDeliveryState.Waiting)]
    [InlineData(914, "", CarrierDeliveryState.Cancelled)]
    [InlineData(916, "", CarrierDeliveryState.Waiting)]
    [InlineData(917, "", CarrierDeliveryState.Lost)]
    [InlineData(1000, "", CarrierDeliveryState.Cancelled)]
    public async Task Get_MapsStatus(int status, string history, CarrierDeliveryState expected)
    {
        string events = string.Join(",", history.Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(code => $$"""{"status":{{code}},"updated_time":1793000000}"""));
        var service = Tracking(HttpStatusCode.OK,
            $$"""{"code":200,"data":[{"id":"{{Code}}","carrier_code":null,"status_code":{{status}},"status_text":"T","history":[{{events}}]}]}""");

        var result = await service.GetAsync(Code, default);

        Assert.Equal(expected, result!.State);
        if (expected == CarrierDeliveryState.Delivered)
        {
            Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1793000000).UtcDateTime, result.OccurredAt);
        }
    }

    [Theory(DisplayName = "Journey: a saved waybill is marked as not sent, without a carrier code")]
    [InlineData("NULL")]
    [InlineData(Code)]
    public async Task Journey_SavedOnly_IsNotSent(string carrierCode)
    {
        var journey = await Tracking(HttpStatusCode.OK, $$"""
            {"code":200,"data":[{"id":"{{Code}}","carrier_code":"{{carrierCode}}","carrier_name":"J&T Express2","status_code":900,
            "status_text":"Đơn mới","tracking_url":"https://donhang.ghn.vn/?order_code=NULL","history":[{"status":900,"status_text":"Đơn mới",
            "status_desc":"Đơn đã lưu chưa được gửi đi","updated_time":1793000000}]}]}
            """).GetJourneyAsync(Code, default);

        Assert.True(journey!.NotSentToCarrier);
        Assert.Equal(("Ready", null, null, "J&T Express2"),
            (journey.Availability, journey.CarrierCode, journey.TrackingUrl, journey.CarrierName));
        Assert.Equal("Đơn đã lưu chưa được gửi đi", Assert.Single(journey.Events).Description);
    }

    [Theory(DisplayName = "Journey: milestones oldest first, carrier code and only a web link")]
    [InlineData("https://jtexpress.vn/track?c=1", "https://jtexpress.vn/track?c=1")]
    [InlineData("javascript:alert(1)", null)]
    public async Task Journey_Accepted(string url, string? expected)
    {
        var journey = await Tracking(HttpStatusCode.OK, $$"""
            {"code":200,"data":[{"id":"{{Code}}","carrier_code":"JT123","status_code":904,"tracking_url":"{{url}}",
            "history":[{"status":904,"status_text":"Giao hàng","updated_time":1793000200},
            {"status":901,"status_text":"Chờ lấy hàng","updated_time":1793000100}]}]}
            """).GetJourneyAsync(Code, default);

        Assert.False(journey!.NotSentToCarrier);
        Assert.Equal(("JT123", expected), (journey.CarrierCode, journey.TrackingUrl));
        Assert.Equal(["Chờ lấy hàng", "Giao hàng"], journey.Events.Select(item => item.Status));
    }

    [Fact(DisplayName = "Journey: a deleted waybill is NotFound, no answer is null")]
    public async Task Journey_MissingOrNoAnswer()
    {
        Assert.Equal("NotFound", (await Tracking(HttpStatusCode.OK, """{"code":200,"data":[]}""")
            .GetJourneyAsync(Code, default))!.Availability);
        Assert.Null(await Tracking(HttpStatusCode.BadGateway, "").GetJourneyAsync(Code, default));
    }

    [Theory(DisplayName = "A refused or failed call is unknown, not a missing waybill")]
    [InlineData(HttpStatusCode.Unauthorized, """{"code":401}""")]
    [InlineData(HttpStatusCode.BadGateway, "<html>")]
    [InlineData(HttpStatusCode.OK, """{"code":500,"data":[]}""")]
    [InlineData(HttpStatusCode.OK, """{"code":200}""")]
    public async Task Get_NoAnswer_IsNull(HttpStatusCode status, string json) =>
        Assert.Null(await Tracking(status, json).GetAsync(Code, default));

    [Theory(DisplayName = "An empty answer or another shipment is NotFound, never a cancellation")]
    [InlineData("""{"code":200,"data":[]}""")]
    [InlineData("""{"code":200,"data":[{"id":"OTHER","order_id":"GS6A9N9PVL","status_code":914}]}""")]
    public async Task Get_Missing_IsNotFound(string json) =>
        Assert.Equal(CarrierDeliveryState.NotFound,
            (await Tracking(HttpStatusCode.OK, json).GetAsync(Code, default))!.State);

    [Fact(DisplayName = "A missing waybill is reported to support once and leaves the order as it is")]
    public async Task Missing_ReportsOnce()
    {
        var (f, shipment) = Dispatched();
        int histories = f.Seller.OrderStatusHistories.Count;

        Assert.True(await f.OrderService.ReportMissingWaybillAsync(501, Code, default));
        Assert.False(await f.OrderService.ReportMissingWaybillAsync(501, Code, default));

        Assert.Equal(1, f.Orders.SupportRequests);
        Assert.Equal(("Shipping", "InTransit"), (f.Seller.Status, shipment.ShipmentStatus));
        Assert.Equal(histories, f.Seller.OrderStatusHistories.Count);
        Assert.Empty(f.Seller.DisputeTickets);
    }

    [Fact(DisplayName = "A missing waybill of an order received meanwhile is not reported")]
    public async Task Missing_Completed_IsIgnored()
    {
        var (f, shipment) = Dispatched();
        f.Seller.Status = "Completed";
        shipment.ShipmentStatus = "Delivered";

        Assert.False(await f.OrderService.ReportMissingWaybillAsync(501, Code, default));
        Assert.Equal(0, f.Orders.SupportRequests);
    }

    [Fact(DisplayName = "Delivered records the carrier's time; the order waits for the customer")]
    public async Task Delivered_KeepsOrderShipping()
    {
        var (f, shipment) = Dispatched();
        var at = f.Clock.Now.UtcDateTime.AddHours(-2);

        Assert.True(await Apply(f, CarrierDeliveryState.Delivered, at));

        Assert.Equal("Shipping", f.Seller.Status);
        Assert.Equal(("Delivered", (DateTime?)at), (shipment.ShipmentStatus, shipment.DeliveredAt));
        Assert.Null(f.Seller.DeliveredAt);
        Assert.Empty(f.Seller.DisputeTickets);
        Assert.Contains("đã giao thành công", f.Seller.OrderStatusHistories.Last().Reason);
        Assert.False(await Apply(f, CarrierDeliveryState.Delivered, at));
    }

    [Fact(DisplayName = "A delivery time before dispatch or in the future is replaced by now")]
    public async Task Delivered_ImplausibleTime_UsesNow()
    {
        foreach (int days in new[] { -30, 30 })
        {
            var (f, shipment) = Dispatched();
            await Apply(f, CarrierDeliveryState.Delivered, f.Clock.Now.UtcDateTime.AddDays(days));
            Assert.Equal(f.Clock.Now.UtcDateTime, shipment.DeliveredAt);
        }
    }

    [Fact(DisplayName = "A failed attempt is DeliveryFailed without a complaint, applied once, undone by redelivery")]
    public async Task Failed_ThenDelivered_Recovers()
    {
        var (f, shipment) = Dispatched();

        Assert.True(await Apply(f, CarrierDeliveryState.Failed));
        Assert.False(await Apply(f, CarrierDeliveryState.Failed));
        Assert.Equal(("DeliveryFailed", "DeliveryFailed"), (f.Seller.Status, f.Seller.Order.OrderStatus));
        Assert.Empty(f.Seller.DisputeTickets);
        Assert.Equal(1, f.Orders.SupportRequests);

        Assert.True(await Apply(f, CarrierDeliveryState.Delivered));
        Assert.Equal(("Shipping", "Shipping"), (f.Seller.Status, f.Seller.Order.OrderStatus));
        Assert.Equal("Delivered", shipment.ShipmentStatus);
    }

    [Theory(DisplayName = "Returned, cancelled and lost parcels go to Customer Support in the customer's name")]
    [InlineData(CarrierDeliveryState.Returned, "Returned", "Returned")]
    [InlineData(CarrierDeliveryState.Cancelled, "DeliveryFailed", "Cancelled")]
    [InlineData(CarrierDeliveryState.Lost, "DeliveryFailed", "Lost")]
    public async Task FinalFailure_OpensComplaint(CarrierDeliveryState state, string status, string shipmentStatus)
    {
        var (f, shipment) = Dispatched();
        decimal available = f.Batch.AvailableQuantity;

        Assert.True(await Apply(f, state));
        Assert.False(await Apply(f, state));

        Assert.Equal((status, shipmentStatus), (f.Seller.Status, shipment.ShipmentStatus));
        Assert.Equal("DeliveryFailed", f.Seller.Order.OrderStatus);
        var ticket = Assert.Single(f.Seller.DisputeTickets);
        Assert.Equal((f.Seller.Order.BuyerUserId, "DeliveryIssue", "Open"),
            (ticket.SubmittedByUserId, ticket.DisputeReason, ticket.TicketStatus));
        Assert.Equal(available, f.Batch.AvailableQuantity);
        Assert.Empty(f.Orders.SavedRefunds);
    }

    [Fact(DisplayName = "A failure under review is not undone by a later delivery and gets no second complaint")]
    public async Task UnderReview_IsLeftToSupport()
    {
        var (f, _) = Dispatched();
        await Apply(f, CarrierDeliveryState.Failed);
        f.Seller.DisputeTickets.Add(new DisputeTicket { TicketStatus = "Open", DisputeReason = "DeliveryIssue" });

        Assert.False(await Apply(f, CarrierDeliveryState.Delivered));
        Assert.Equal("DeliveryFailed", f.Seller.Status);
        Assert.True(await Apply(f, CarrierDeliveryState.Returned));
        Assert.Single(f.Seller.DisputeTickets);
    }

    [Theory(DisplayName = "Waiting changes nothing, and an order already completed or refunded is left alone")]
    [InlineData("Shipping", CarrierDeliveryState.Waiting)]
    [InlineData("Shipping", CarrierDeliveryState.Moving)]
    [InlineData("Shipping", CarrierDeliveryState.NotFound)]
    [InlineData("Completed", CarrierDeliveryState.Cancelled)]
    [InlineData("RefundPending", CarrierDeliveryState.Cancelled)]
    public async Task NothingToDo_ChangesNothing(string status, CarrierDeliveryState state)
    {
        var (f, shipment) = Dispatched();
        f.Seller.Status = status;

        Assert.False(await Apply(f, state));
        Assert.Equal((status, "InTransit"), (f.Seller.Status, shipment.ShipmentStatus));
        Assert.Equal(0, f.Work.Commits);
    }

    private static Task<bool> Apply(CommerceFixture f, CarrierDeliveryState state, DateTime? at = null) =>
        f.OrderService.ApplyCarrierStatusAsync(501, Code, new CarrierTracking(state, "Goship text", at), default);

    private static (CommerceFixture Fixture, Shipment Shipment) Dispatched()
    {
        var f = new CommerceFixture();
        f.Seller.Status = "Shipping";
        f.Seller.Order.OrderStatus = "Shipping";
        var shipment = new Shipment
        {
            ShipmentId = 1, TrackingNumber = Code, ShipmentStatus = "InTransit",
            ShippedAt = f.Clock.Now.UtcDateTime.AddDays(-1)
        };
        f.Seller.Shipments.Add(shipment);
        return (f, shipment);
    }

    private static GoshipTrackingService Tracking(HttpStatusCode status, string json) => new(
        new GoshipClient(new HttpClient(new Stub(status, json)) { BaseAddress = new Uri("https://goship.test/api/v2/") }),
        Options.Create(new GoshipOptions { Enabled = true, AccessToken = "token" }));

    private sealed class Stub(HttpStatusCode status, string json) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Assert.Equal($"/api/v2/shipments/search?code={Code}", request.RequestUri!.PathAndQuery);
            return Task.FromResult(new HttpResponseMessage(status)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            });
        }
    }
}
