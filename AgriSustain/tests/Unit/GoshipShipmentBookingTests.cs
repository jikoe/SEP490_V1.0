using System.Net;
using System.Text;
using System.Text.Json;
using AgriSustain.Application.DTOs.Checkout;
using AgriSustain.Application.Interfaces;
using AgriSustain.Application.Services;
using AgriSustain.Infrastructure.Shipping;
using AgriSustain.UnitTests.UT1X;
using Microsoft.Extensions.Options;
using Xunit;

namespace AgriSustain.UnitTests;

/// <summary>UC-FAR-06 start shipping creates a Goship waybill (POST /rates → POST /shipments).</summary>
public sealed class GoshipShipmentBookingTests
{
    private const string Rates = """
        {"code":200,"status":"success","data":[
          {"id":"rate-fast","carrier_name":"Best","service":"Nhanh","total_fee":30000},
          {"id":"rate-cheap","carrier_name":"GHTK","service":"Chậm","total_fee":19540}]}
        """;

    private const string Created = """
        {"code":200,"status":"success","data":[],"id":"GSL9VBJ2Y6","shipment_status":901,
         "shipment_status_txt":"Chờ lấy hàng","cod":0,"fee":19540,"tracking_number":"GA6NWFXL",
         "carrier":"Giao Hàng Tiết Kiệm","carrier_short_name":"ghtk"}
        """;

    [Fact(DisplayName = "[UC-FAR-06] Booking quotes the route, then creates the waybill with the cheapest Standard rate")]
    public async Task Book_CreatesShipmentWithSelectedRate()
    {
        var handler = new QueueHandler((HttpStatusCode.OK, Rates), (HttpStatusCode.OK, Created));

        var result = await Service(handler).BookAsync(Request(), default);

        Assert.True(result.Succeeded);
        Assert.Equal("GSL9VBJ2Y6", result.CarrierShipmentId);
        Assert.Equal("GA6NWFXL", result.TrackingNumber);
        Assert.Equal("Giao Hàng Tiết Kiệm", result.CarrierName);
        Assert.Equal(19540, result.Fee);
        Assert.Equal(["POST /api/v2/rates", "POST /api/v2/shipments"], handler.Calls);

        using var body = JsonDocument.Parse(handler.Bodies[1]!);
        var shipment = body.RootElement.GetProperty("shipment");
        Assert.Equal("rate-cheap", shipment.GetProperty("rate").GetString());
        Assert.Equal(1, shipment.GetProperty("payer").GetInt32());
        Assert.Equal("SO-1", shipment.GetProperty("order_id").GetString());
        var from = shipment.GetProperty("address_from");
        Assert.Equal("Test Farm", from.GetProperty("name").GetString());
        Assert.Equal("0901000001", from.GetProperty("phone").GetString());
        Assert.Equal("700000", from.GetProperty("city").GetString());
        Assert.Equal("700100", from.GetProperty("district").GetString());
        Assert.Equal("27", from.GetProperty("ward").GetString());
        var to = shipment.GetProperty("address_to");
        Assert.Equal("100300", to.GetProperty("district").GetString());
        Assert.Equal("37", to.GetProperty("ward").GetString());
        var parcel = shipment.GetProperty("parcel");
        Assert.Equal(0, parcel.GetProperty("cod").GetInt64());
        Assert.Equal(150000, parcel.GetProperty("amount").GetInt64());
        Assert.Equal(5000, parcel.GetProperty("weight").GetInt32());
    }

    [Fact(DisplayName = "[UC-FAR-06] Sandbox answer: tracking_number \"NULL\" (status 900, no carrier_error) keeps the Goship code")]
    public async Task Book_SandboxNullTracking_UsesGoshipCode()
    {
        // Real sandbox response of 2026-12-22 (POST /shipments with a jnt2 rate).
        var handler = new QueueHandler((HttpStatusCode.OK, Rates), (HttpStatusCode.OK, """
            {"code":200,"status":"success","data":[],"id":"GS8EVKV1N6","new_location":0,"shipment_status":900,
             "shipment_status_txt":"Đơn mới","cod":0,"fee":15700,"tracking_number":"NULL","carrier":"J&T Express2",
             "is_recall":0,"carrier_short_name":"jnt2","sorting_code":"","return_sorting_code":"",
             "amount_return_shop":-15700,"created_at":"22/12/2026 20:10:58"}
            """));

        var result = await Service(handler).BookAsync(Request(), default);

        Assert.True(result.Succeeded);
        Assert.Equal("GS8EVKV1N6", result.CarrierShipmentId);
        Assert.Equal("GS8EVKV1N6", result.TrackingNumber);
        Assert.Equal("J&T Express2", result.CarrierName);
        Assert.Equal(15700, result.Fee);
        Assert.Equal(2, handler.Calls.Count);
    }

    [Fact(DisplayName = "[UC-FAR-06] FreshExpress books the cheapest fast rate; rates keyed by number are read too")]
    public async Task Book_FreshExpress_ReadsObjectKeyedRates()
    {
        var handler = new QueueHandler((HttpStatusCode.OK, """
            {"code":200,"status":"success","data":{"0":{"id":"rate-cheap","service":"Chậm","total_fee":19540},
              "1":{"id":"rate-fast","service":"Hỏa tốc","total_fee":30000}}}
            """), (HttpStatusCode.OK, Created));

        var result = await Service(handler).BookAsync(Request() with { DeliveryMethod = "FreshExpress" }, default);

        Assert.True(result.Succeeded);
        using var body = JsonDocument.Parse(handler.Bodies[1]!);
        Assert.Equal("rate-fast", body.RootElement.GetProperty("shipment").GetProperty("rate").GetString());
    }

    [Fact(DisplayName = "[UC-FAR-06] A carrier error (status 900) fails the booking and removes the saved waybill")]
    public async Task Book_CarrierError_DeletesShipment()
    {
        var handler = new QueueHandler((HttpStatusCode.OK, Rates), (HttpStatusCode.OK, """
            {"code":200,"status":"success","id":"GSERR1","shipment_status":900,"carrier_error":"Sai số điện thoại"}
            """), (HttpStatusCode.OK, """{"code":200,"status":"success"}"""));

        var result = await Service(handler).BookAsync(Request(), default);

        Assert.False(result.Succeeded);
        Assert.False(result.IsDataError);
        Assert.Contains("Sai số điện thoại", result.Error);
        Assert.Equal("DELETE /api/v2/shipments/GSERR1", handler.Calls[2]);
    }

    [Fact(DisplayName = "[UC-FAR-06] Goship 422 is a data error carrying Goship's message")]
    public async Task Book_ValidationError_IsDataError()
    {
        var handler = new QueueHandler((HttpStatusCode.OK, Rates), (HttpStatusCode.UnprocessableEntity, """
            {"code":422,"status":"error","message":"The given data was invalid.",
             "errors":{"shipment.address_to.ward":["Phường/xã không hợp lệ."]}}
            """));

        var result = await Service(handler).BookAsync(Request(), default);

        Assert.False(result.Succeeded);
        Assert.True(result.IsDataError);
        Assert.Contains("Phường/xã không hợp lệ.", result.Error);
    }

    [Fact(DisplayName = "[UC-FAR-06] Missing pickup address or phone is reported without calling Goship")]
    public async Task Book_MissingFarmData_DoesNotCallGoship()
    {
        var handler = new QueueHandler();
        var service = Service(handler);

        var noPickup = await service.BookAsync(Request() with
        {
            FarmerProfileId = 99,
            From = Request().From with { ProvinceCode = null, DistrictCode = null }
        }, default);
        var noPhone = await service.BookAsync(Request() with { From = Request().From with { Phone = "" } }, default);

        var noFromWard = await service.BookAsync(Request() with { From = Request().From with { WardCode = null } }, default);
        var noToWard = await service.BookAsync(Request() with { To = Request().To with { WardCode = null } }, default);

        Assert.Contains("phường/xã", noFromWard.Error);
        Assert.Contains("phường/xã", noToWard.Error);
        Assert.True(noPickup.IsDataError);
        Assert.Contains("địa chỉ lấy hàng", noPickup.Error);
        Assert.True(noPhone.IsDataError);
        Assert.Empty(handler.Calls);
    }

    [Fact(DisplayName = "[UC-FAR-06] Goship unreachable is a retryable failure")]
    public async Task Book_GoshipDown_IsUnavailable()
    {
        var handler = new QueueHandler((HttpStatusCode.Unauthorized, """{"code":401,"status":"error"}"""));

        var result = await Service(handler).BookAsync(Request(), default);

        Assert.False(result.Succeeded);
        Assert.False(result.IsDataError);
    }

    [Fact(DisplayName = "[UC-FAR-06] Start shipping saves the Goship tracking number on the shipment")]
    public async Task StartShipping_WithGoship_SavesTrackingNumber()
    {
        var f = new CommerceFixture();
        f.Seller.Status = "ReadyToShip";
        var booking = new FakeBooking(ShipmentBookingResult.Booked("GS1", "GA6NWFXL", "GHTK", 19540));

        var result = await Service(f, booking).ActAsync(101, 501, "start-shipping", f.Action(), default);

        Assert.True(result.IsSuccess);
        Assert.Equal("Shipping", f.Seller.Status);
        var shipment = Assert.Single(f.Seller.Shipments);
        Assert.Equal("GA6NWFXL", shipment.TrackingNumber);
        Assert.Equal("Goship dispatch GA6NWFXL", Assert.Single(f.Orders.Movements).Reason);
        Assert.Contains("mã vận đơn GA6NWFXL", f.Seller.OrderStatusHistories.Last().Reason);
        Assert.Equal("SO-1", Assert.Single(booking.Requests).OrderCode);
        Assert.Equal(1, f.Work.Commits);
    }

    [Fact(DisplayName = "[UC-FAR-06] An order without Goship address data is not dispatched; the farm sees the reason")]
    public async Task StartShipping_MissingGoshipData_IsRefused()
    {
        var f = new CommerceFixture();
        f.Seller.Status = "ReadyToShip";
        var booking = new FakeBooking(ShipmentBookingResult.InvalidData("Đơn hàng không có mã tỉnh/quận."));

        var result = await Service(f, booking).ActAsync(101, 501, "start-shipping", f.Action(), default);

        Assert.False(result.IsSuccess);
        Assert.Equal("CONFLICT", result.Error!.Code);
        Assert.Equal("Đơn hàng không có mã tỉnh/quận.", result.Error.Message);
        Assert.Equal("ReadyToShip", f.Seller.Status);
        Assert.Empty(f.Seller.Shipments);
        Assert.Empty(f.Orders.Movements);
        Assert.Equal(5, f.Batch.ReservedQuantity);
        Assert.Equal(0, f.Work.Commits);
    }

    [Fact(DisplayName = "[UC-FAR-06] Goship disabled refuses the dispatch without calling Goship")]
    public async Task Book_GoshipDisabled_IsUnavailable()
    {
        var handler = new QueueHandler();
        var service = new GoshipShipmentBookingService(
            new GoshipClient(new HttpClient(handler) { BaseAddress = new Uri("https://sandbox.goship.io/api/v2/") }),
            Options.Create(new GoshipOptions { Enabled = false, AccessToken = "token" }));

        var result = await service.BookAsync(Request(), default);

        Assert.False(result.Succeeded);
        Assert.False(result.IsDataError);
        Assert.Empty(handler.Calls);
    }

    [Fact(DisplayName = "[UC-FAR-06] A failed Goship booking leaves the order ready to ship with stock reserved")]
    public async Task StartShipping_BookingFails_ChangesNothing()
    {
        var f = new CommerceFixture();
        f.Seller.Status = "ReadyToShip";
        var booking = new FakeBooking(ShipmentBookingResult.Unavailable("Không tạo được vận đơn Goship."));

        var result = await Service(f, booking).ActAsync(101, 501, "start-shipping", f.Action(), default);

        Assert.False(result.IsSuccess);
        Assert.Equal("UNAVAILABLE", result.Error!.Code);
        Assert.Equal("ReadyToShip", f.Seller.Status);
        Assert.Empty(f.Seller.Shipments);
        Assert.Equal(5, f.Batch.ReservedQuantity);
        Assert.Equal(0, f.Work.Commits);
    }

    [Fact(DisplayName = "[UC-FAR-06] When the order cannot be saved, the Goship waybill is removed")]
    public async Task StartShipping_CommitFails_CancelsWaybill()
    {
        var f = new CommerceFixture();
        f.Seller.Status = "ReadyToShip";
        f.Work.FailCommit = true;
        var booking = new FakeBooking(ShipmentBookingResult.Booked("GS1", "GA6NWFXL", "GHTK", 19540));

        await Assert.ThrowsAsync<IOException>(() =>
            Service(f, booking).ActAsync(101, 501, "start-shipping", f.Action(), default));

        Assert.Equal(["GS1"], booking.Cancelled);
    }

    private static OrderFulfillmentService Service(CommerceFixture f, IShipmentBookingService booking)
    {
        var rules = new FulfillmentRules(f.Clock);
        return new OrderFulfillmentService(f.Orders, f.Work, rules, f.Clock, f.Files, booking,
            refundService: new OrderRefundService(f.Orders, rules, f.Clock));
    }

    private static GoshipShipmentBookingService Service(HttpMessageHandler handler) => new(
        new GoshipClient(new HttpClient(handler) { BaseAddress = new Uri("https://sandbox.goship.io/api/v2/") }),
        Options.Create(new GoshipOptions { Enabled = true, AccessToken = "token" }));

    private static ShipmentBookingRequest Request() => new(
        1,
        "SO-1",
        new ShipmentParty("Test Farm", "0901000001", "Thôn 1", "700000", "700100", "27"),
        new ShipmentParty("Khách", "0902000002", "12 Láng Hạ", "100000", "100300", "37"),
        [new ShippingPackageLine("kg", 5)],
        150000,
        "Standard",
        null);

    private sealed class QueueHandler(params (HttpStatusCode Status, string Json)[] responses) : HttpMessageHandler
    {
        private readonly Queue<(HttpStatusCode Status, string Json)> _responses = new(responses);

        public List<string> Calls { get; } = [];

        public List<string?> Bodies { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Calls.Add($"{request.Method} {request.RequestUri!.AbsolutePath}");
            Bodies.Add(request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken));
            var (status, json) = _responses.Dequeue();
            return new HttpResponseMessage(status)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            };
        }
    }
}
