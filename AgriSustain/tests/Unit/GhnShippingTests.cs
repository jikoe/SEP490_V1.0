using System.Net;
using System.Text;
using System.Text.Json;
using AgriSustain.Application.DTOs.Checkout;
using AgriSustain.Application.DTOs.Orders;
using AgriSustain.Application.Interfaces;
using AgriSustain.Infrastructure.Shipping;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using Xunit;

namespace AgriSustain.UnitTests;

/// <summary>GHN connection: address matching by name, fee, waybill, status and the carrier switch.</summary>
public class GhnShippingTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 27, 3, 0, 0, TimeSpan.Zero);

    // ---- Addresses -------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("Quận Thanh Xuân", 1)]
    [InlineData("quận  thanh xuân", 1)]
    [InlineData("Thị xã Sapa", 2)] // written "Sa Pa" at GHN
    [InlineData("Huyện Phú Quí", 3)] // one of GHN's other names
    [InlineData("Huyện Cát Hải", 4)] // "Huyện đảo Cát Hải"
    [InlineData("Quận 01", 5)]
    [InlineData("Quận 11", null)]
    [InlineData("Bình Thạnh", 7)] // accents decide between two alike names
    [InlineData("Binh Thanh", null)] // could be either: never guessed
    [InlineData("", null)]
    [InlineData(null, null)]
    public void Match_ByName(string? name, int? expected)
    {
        GhnDistrict[] places =
        [
            new(1, "Quận Thanh Xuân", null, 1), new(2, "Thị xã Sa Pa", null, 1),
            new(3, "Huyện đảo Phú Quý", ["Phú Quí", "Huyện Phú Quí"], 1), new(4, "Huyện đảo Cát Hải", [], 1),
            new(5, "Quận 1", null, 1), new(6, "Bình Thanh", null, 1), new(7, "Bình Thạnh", null, 1),
        ];

        Assert.Equal(expected, GhnAddressResolver.Match(places, name)?.Id);
    }

    [Fact]
    public async Task Resolve_SkipsClosedDistrict_AndCachesTheCatalogue()
    {
        var f = new Fixture();

        var first = await f.Resolver.ResolveAsync("100000", "100700", "85", default);
        int calls = f.Http.Calls.Count;
        await f.Resolver.ResolveAsync("100000", "100700", "85", default);

        Assert.Equal(new GhnAddress("Hà Nội", 1493, "Quận Thanh Xuân", "1A0707", "Phường Thượng Đình"), first.Address);
        Assert.Equal(calls, f.Http.Calls.Count);
    }

    // ---- Fee -------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Rate_IsAnOrderPreview_WithoutPersonalData()
    {
        var f = new Fixture();

        var rate = await f.Rates.GetRateAsync(Quote(), default);

        Assert.Equal(new ShippingRateResult(true, 20900), rate);
        var body = f.Http.Body("preview");
        Assert.Equal("Phường Vĩnh Phúc", body.GetProperty("from_ward_name").GetString());
        Assert.Equal("Phường Thượng Đình", body.GetProperty("to_ward_name").GetString());
        Assert.Equal(2000, body.GetProperty("weight").GetInt32());
        Assert.Equal(2, body.GetProperty("service_type_id").GetInt32());
        Assert.DoesNotContain("0987654321", body.GetRawText());
        Assert.DoesNotContain("Nguyễn Văn A", body.GetRawText());
    }

    [Fact]
    public async Task Rate_WithoutRecipientWard_UsesTheFeeApi()
    {
        var f = new Fixture();

        var rate = await f.Rates.GetRateAsync(Quote(ward: ""), default);

        Assert.Equal(new ShippingRateResult(true, 21000), rate);
        Assert.Equal(1493, f.Http.Body("fee").GetProperty("to_district_id").GetInt32());
    }

    [Theory]
    [InlineData("2026-12-28T16:59:59Z", true)] // tomorrow in Viet Nam
    [InlineData("2026-12-30T16:59:59Z", false)]
    public async Task Rate_Express_DependsOnGhnArrivalDate(string arrival, bool supported)
    {
        var f = new Fixture();
        f.Http.Answers["preview"] = (200, Ok($$"""{"order_code":"","total_fee":20900,"expected_delivery_time":"{{arrival}}"}"""));

        Assert.Equal(supported, (await f.Rates.GetRateAsync(Quote("FreshExpress"), default))!.IsSupported);
    }

    [Fact]
    public async Task Rate_HeavyParcel_UsesTheHeavyService()
    {
        var f = new Fixture();

        await f.Rates.GetRateAsync(Quote(kilograms: 20, declared: 9_000_000), default);

        Assert.Equal(5, f.Http.Body("preview").GetProperty("service_type_id").GetInt32());
        Assert.Equal(5_000_000, f.Http.Body("preview").GetProperty("insurance_value").GetInt64());
    }

    [Theory]
    [InlineData("WEIGHT_IS_OVER_LIMIT", false)]
    [InlineData("SERVER_ERR_COMMON", null)] // a route GHN cannot serve now: no fee, so nobody pays for it
    public async Task Rate_RefusedPreview(string code, bool? supported)
    {
        var f = new Fixture();
        f.Http.Answers["preview"] = (400, $$"""{"code":400,"message":"x","data":null,"code_message":"{{code}}"}""");

        Assert.Equal(supported, (await f.Rates.GetRateAsync(Quote(), default))?.IsSupported);
    }

    [Fact]
    public async Task Rate_PlaceUnknownToGhn_IsNotSupported()
    {
        var f = new Fixture();

        Assert.False((await f.Rates.GetRateAsync(Quote(ward: "86"), default))!.IsSupported);
        Assert.DoesNotContain(f.Http.Calls, call => call.Path.EndsWith("preview", StringComparison.Ordinal));
    }

    // ---- Waybill ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task Book_SendsFarmAndRecipient_AndReturnsTheCode()
    {
        var f = new Fixture();

        var result = await f.Booking.BookAsync(Order(), default);

        Assert.Equal(ShipmentBookingResult.Booked("LYKL4X", "LYKL4X", "Giao Hàng Nhanh", 20900), result);
        var body = f.Http.Body("create");
        Assert.Equal("SO-1", body.GetProperty("client_order_code").GetString());
        Assert.Equal("Nông trại A", body.GetProperty("from_name").GetString());
        Assert.Equal("Phường Vĩnh Phúc", body.GetProperty("return_ward_name").GetString());
        Assert.Equal("0987654321", body.GetProperty("to_phone").GetString());
        Assert.Equal(0, body.GetProperty("cod_amount").GetInt64());
        Assert.Equal(1, body.GetProperty("payment_type_id").GetInt32());
    }

    [Theory]
    [InlineData(null, null, null)]
    [InlineData("100000", "100100", null)]
    public async Task FarmWithoutFullPickup_IsRefused_NeverSentFromTheConfiguredOne(string? province,
        string? district, string? ward)
    {
        var f = new Fixture();
        var order = Order();

        var pickup = province is null ? null : new ShippingPickup(province, district!, ward);

        var result = await f.Booking.BookAsync(order with
        {
            From = order.From with { ProvinceCode = province, DistrictCode = district, WardCode = ward },
        }, default);

        Assert.True(result.IsDataError);
        Assert.Contains("Hồ sơ", result.Error);
        Assert.False(f.Rates.HasPickupAddress(1, pickup));
        Assert.Null(await f.Rates.GetRateAsync(Quote() with { Pickup = pickup }, default));
        Assert.Empty(f.Http.Calls);
    }

    [Theory]
    [InlineData(400, "PHONE_INVALID", true)]
    [InlineData(400, "SERVER_ERR_COMMON", false)]
    [InlineData(401, "", false)]
    [InlineData(500, "", false)]
    public async Task Book_Refused_TellsDataErrorsFromOutages(int status, string code, bool dataError)
    {
        var f = new Fixture();
        f.Http.Answers["create"] = (status, $$"""{"code":{{status}},"message":"Lý do của GHN","code_message":"{{code}}"}""");

        var result = await f.Booking.BookAsync(Order(), default);

        Assert.False(result.Succeeded);
        Assert.Equal(dataError, result.IsDataError);
        Assert.Contains("Lý do của GHN", result.Error);
    }

    [Theory]
    [InlineData("86", "Phường Hạ Đình")]
    [InlineData("999", "phường/xã 999")]
    public async Task Book_PlaceUnknownToGhn_NamesThePlace(string ward, string named)
    {
        var f = new Fixture();
        var order = Order();

        var result = await f.Booking.BookAsync(order with { To = order.To with { WardCode = ward } }, default);

        Assert.True(result.IsDataError);
        Assert.Contains(named, result.Error);
    }

    [Theory]
    [InlineData("""[{"order_code":"LYKL4X","result":true}]""", true)]
    [InlineData("""[{"order_code":"LYKL4X","result":false}]""", false)]
    public async Task Cancel_ReportsWhatGhnDid(string data, bool expected)
    {
        var f = new Fixture();
        f.Http.Answers["cancel"] = (200, Ok(data));

        Assert.Equal(expected, await f.Booking.CancelAsync("LYKL4X", default));
    }

    // ---- Status ----------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("ready_to_pick", CarrierDeliveryState.Waiting)]
    [InlineData("picking", CarrierDeliveryState.Waiting)]
    [InlineData("picked", CarrierDeliveryState.Moving)]
    [InlineData("delivering", CarrierDeliveryState.Moving)]
    [InlineData("delivered", CarrierDeliveryState.Delivered)]
    [InlineData("delivery_fail", CarrierDeliveryState.Failed)]
    [InlineData("returning", CarrierDeliveryState.Failed)]
    [InlineData("returned", CarrierDeliveryState.Returned)]
    [InlineData("cancel", CarrierDeliveryState.Cancelled)]
    [InlineData("lost", CarrierDeliveryState.Lost)]
    [InlineData("something_new", CarrierDeliveryState.Waiting)]
    public async Task Status_IsMapped(string status, CarrierDeliveryState expected)
    {
        var f = new Fixture();
        f.Http.Answers["detail"] = (200, Detail(status));

        var tracking = await f.Tracking.GetAsync("LYKL4X", default);

        Assert.Equal(expected, tracking!.State);
        Assert.Equal("GHN", tracking.Provider);
        Assert.Equal(new DateTime(2026, 12, 27, 5, 0, 0, DateTimeKind.Utc), tracking.OccurredAt);
    }

    [Fact]
    public async Task Journey_StartsWithTheCreation()
    {
        var f = new Fixture();
        f.Http.Answers["detail"] = (200, Detail("picked"));

        var journey = await f.Tracking.GetJourneyAsync("LYKL4X", default);

        Assert.Equal(["Đã tạo vận đơn, chờ lấy hàng", "Đã lấy hàng"], journey!.Events.Select(item => item.Status));
        Assert.Equal("https://tracking.ghn.dev/?order_code=LYKL4X", journey.TrackingUrl);
        Assert.False(journey.NotSentToCarrier);
    }

    [Theory]
    [InlineData(200, """{"code":200,"message":"Success","data":null}""", true, false)]
    [InlineData(400, """{"code":400,"message":"Not support change field: to_address with order status: delivered","data":null}""", false, true)]
    [InlineData(500, "", false, false)]
    public async Task UpdateRecipient_SendsOnlyTheRecipient(int status, string json, bool succeeded, bool refused)
    {
        var f = new Fixture();
        f.Http.Answers["update"] = (status, json);

        var result = await f.Booking.UpdateRecipientAsync("LYKL4X", "Trần B", "0912345678", "12 Lê Lợi", default);

        Assert.Equal((succeeded, refused), (result.Succeeded, result.IsRefused));
        Assert.Equal(["order_code", "to_name", "to_phone", "to_address"],
            f.Http.Body("update").EnumerateObject().Select(field => field.Name));
    }

    [Theory]
    [InlineData(200, """{"code":200,"data":[{"order_code":"LYKL4X","result":true,"message":"OK"}]}""", true, false)]
    [InlineData(200, """{"code":200,"data":[{"order_code":"LYKL4X","result":false,"message":"Trạng thái đơn hàng không hợp lệ"}]}""", false, true)]
    [InlineData(200, """{"code":200,"data":[]}""", false, false)]
    [InlineData(500, "", false, false)]
    public async Task Redeliver_ReadsTheResultOfTheOrder_NotTheHttpStatus(int status, string json, bool succeeded, bool refused)
    {
        var f = new Fixture();
        f.Http.Answers["storing"] = (status, json);

        var result = await f.Booking.RedeliverAsync("LYKL4X", default);

        Assert.Equal((succeeded, refused), (result.Succeeded, result.IsRefused));
        Assert.Equal("LYKL4X", f.Http.Body("storing").GetProperty("order_codes")[0].GetString());
    }

    // ---- Two carriers ----------------------------------------------------------------------------------------

    [Theory]
    [InlineData(200, """{"code":200,"data":[{"id":"GS1","status_code":905,"status_text":"Giao thành công"}]}""", CarrierDeliveryState.Delivered)]
    [InlineData(200, """{"code":200,"data":[]}""", CarrierDeliveryState.NotFound)]
    [InlineData(500, "", null)] // Goship silent: not proof that the waybill is gone
    public async Task Router_AsksGoshipWhenGhnDoesNotKnowTheWaybill(int status, string json, CarrierDeliveryState? expected)
    {
        var f = new Fixture();
        f.Http.Answers["detail"] = (400, UnknownOrder);
        var goship = new Stub();
        goship.Answers["search"] = (status, json);
        var router = f.Router(goship, "GHN");

        Assert.Equal(expected, (await router.GetAsync("GS1", default))?.State);
    }

    [Fact]
    public async Task Router_CarrierInUseAnswers_OtherIsNotAsked()
    {
        var f = new Fixture();
        f.Http.Answers["detail"] = (200, Detail("delivered"));
        var goship = new Stub();

        await f.Router(goship, "GHN").GetJourneyAsync("LYKL4X", default);

        Assert.Empty(goship.Calls);
    }

    // ---- Helpers ---------------------------------------------------------------------------------------------

    private const string UnknownOrder =
        """{"code":400,"message":"Lỗi gọi API: corev2_tenant_order_detail - Đơn hàng không tồn tại","data":null}""";

    private static string Ok(string data) => $$"""{"code":200,"message":"Success","data":{{data}}}""";

    private static string Detail(string status) => Ok($$"""
        {"order_code":"LYKL4X","status":"{{status}}","created_date":"2026-12-27T04:00:00Z",
         "log":[{"status":"{{status}}","updated_date":"2026-12-27T05:00:00Z"}]}
        """);

    private static ShippingRateRequest Quote(string method = "Standard", string ward = "85", decimal kilograms = 2,
        decimal declared = 200_000) =>
        new(1, new CheckoutAddress("Nguyễn Văn A", "0987654321", "100000", "", "100700", "", ward, "", "Số 5"),
            [new ShippingPackageLine("kg", kilograms)], declared, method, new ShippingPickup("100000", "100100", "63"));

    private static ShipmentBookingRequest Order() => new(1, "SO-1",
        new ShipmentParty("Nông trại A", "0912000001", "Thôn 1", "100000", "100100", "63"),
        new ShipmentParty("Nguyễn Văn A", "0987654321", "Số 5", "100000", "100700", "85"),
        [new ShippingPackageLine("kg", 2)], 200_000, "Standard", null);

    private sealed class Fixture
    {
        private readonly IOptions<GhnOptions> _ghn = Options.Create(new GhnOptions { Token = "test", ShopId = 1 });

        private readonly IOptions<GoshipOptions> _goship = Options.Create(new GoshipOptions
        {
            Enabled = true,
            AccessToken = "test",
            PickupLocations = { ["1"] = new GoshipPickupLocationOptions { City = "100000", District = "100100", Ward = "63" } },
        });

        public Fixture()
        {
            Http.Answers["province"] = (200, Ok("""[{"ProvinceID":201,"ProvinceName":"Hà Nội"},{"ProvinceID":999,"ProvinceName":"Hà Nội 02"}]"""));
            Http.Answers["district"] = (200, Ok("""
                [{"DistrictID":1484,"DistrictName":"Quận Ba Đình","Status":1},
                 {"DistrictID":7,"DistrictName":"Quận Thanh Xuân","Status":2},
                 {"DistrictID":1493,"DistrictName":"Quận Thanh Xuân","Status":1}]
                """));
            Http.Answers["ward?district_id=1484"] = (200, Ok("""[{"WardCode":"1A0112","WardName":"Phường Vĩnh Phúc","Status":1}]"""));
            Http.Answers["ward?district_id=1493"] = (200, Ok("""[{"WardCode":"1A0707","WardName":"Phường Thượng Đình","Status":1}]"""));
            Http.Answers["fee"] = (200, Ok("""{"total":21000}"""));
            Http.Answers["preview"] = (200, Ok("""{"order_code":"","total_fee":20900,"expected_delivery_time":"2026-12-28T16:59:59Z"}"""));
            Http.Answers["create"] = (200, Ok("""{"order_code":"LYKL4X","total_fee":20900}"""));

            var client = new GhnClient(new HttpClient(Http) { BaseAddress = new Uri("https://ghn.test/") });
            Resolver = new GhnAddressResolver(new Catalog(), client, new MemoryCache(new MemoryCacheOptions()));
            Rates = new GhnShippingRateProvider(client, Resolver, _ghn, _goship, new Clock());
            Booking = new GhnShipmentBookingService(client, Resolver, _ghn, _goship);
            Tracking = new GhnTrackingService(client, _ghn);
        }

        public Stub Http { get; } = new();

        public GhnAddressResolver Resolver { get; }

        public GhnShippingRateProvider Rates { get; }

        public GhnShipmentBookingService Booking { get; }

        public GhnTrackingService Tracking { get; }

        public CarrierTrackingRouter Router(Stub goship, string carrier) => new(
            new GoshipTrackingService(new GoshipClient(new HttpClient(goship) { BaseAddress = new Uri("https://goship.test/") }), _goship),
            Tracking, Options.Create(new ShippingOptions { Carrier = carrier }));
    }

    private sealed class Clock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Catalog : IAddressCatalog
    {
        public Task<IReadOnlyList<ProvinceOption>> GetProvincesAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ProvinceOption>>([new("100000", "Hà Nội")]);

        public Task<IReadOnlyList<DistrictOption>> GetDistrictsAsync(string provinceCode, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<DistrictOption>>(
                [new("100100", "100000", "Quận Ba Đình"), new("100700", "100000", "Quận Thanh Xuân")]);

        public Task<IReadOnlyList<WardOption>> GetWardsAsync(string districtCode, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<WardOption>>(districtCode == "100100"
                ? [new("63", "100100", "Phường Vĩnh Phúc")]
                : [new("85", "100700", "Phường Thượng Đình"), new("86", "100700", "Phường Hạ Đình")]);

        public Task<CheckoutAddress?> NormalizeAsync(CheckoutAddress address, CancellationToken cancellationToken) =>
            Task.FromResult<CheckoutAddress?>(address);
    }

    private sealed class Stub : HttpMessageHandler
    {
        /// <summary>Answer per end of the address, or per last path segment.</summary>
        public Dictionary<string, (int Status, string Json)> Answers { get; } = [];

        public List<(string Path, string Body)> Calls { get; } = [];

        public JsonElement Body(string name) => JsonDocument.Parse(
            Calls.Last(call => call.Path.EndsWith("/" + name, StringComparison.Ordinal)).Body).RootElement;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Calls.Add((request.RequestUri!.AbsolutePath,
                request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken)));
            string tail = request.RequestUri.PathAndQuery.Split('/')[^1];
            var (status, json) = Answers.TryGetValue(tail, out var exact) ? exact : Answers[tail.Split('?')[0]];
            return new HttpResponseMessage((HttpStatusCode)status)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            };
        }
    }
}
