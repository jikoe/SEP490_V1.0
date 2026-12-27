using AgriSustain.Application.DTOs.Orders;
using AgriSustain.Application.Interfaces;
using AgriSustain.Application.Services;
using AgriSustain.Domain.Entities;
using Xunit;

namespace AgriSustain.UnitTests.UT1X;

/// <summary>UC-RC-04: typed street address, and correcting the recipient after the order was placed.</summary>
[Trait("UseCase", "UC-RC-04")]
public sealed class BuyerRecipientTests
{
    [Theory]
    [InlineData("12 Nguyễn Trãi", true)]
    [InlineData("Số 5", true)]
    [InlineData("Ấp 3", true)]
    [InlineData("Cạnh chợ xã", true)]
    [InlineData("abc", false)]
    [InlineData("12345", false)]
    [InlineData("...", false)]
    [InlineData("aaaa 12", false)]
    [InlineData(" ", false)]
    [InlineData(null, false)]
    public void Detail_MustBeUsable(string? detail, bool expected) =>
        Assert.Equal(expected, RecipientRules.IsUsableDetail(detail));

    [Theory]
    [InlineData("PendingPayment", true)]
    [InlineData("Pending", true)]
    [InlineData("ReadyToShip", true)]
    [InlineData("Shipping", true)]
    [InlineData("DeliveryFailed", true)]
    [InlineData("Delivered", false)]
    [InlineData("Completed", false)]
    [InlineData("Returned", false)]
    [InlineData("Cancelled", false)]
    public void CanEdit_ByStage(string status, bool expected)
    {
        var f = new Setup();
        f.Seller.Status = status;
        Assert.Equal(expected, RecipientRules.CanEdit(f.Seller.Order));
    }

    [Fact]
    public async Task BeforeDispatch_ChangesTheOrder_NotTheCarrier()
    {
        var f = new Setup();
        f.Seller.Status = "Confirmed";
        f.Seller.OrderStatusHistories.Add(new OrderStatusHistory { NewStatus = "Confirmed", OccurredAt = f.Fixture.Clock.Now.UtcDateTime.AddHours(-5) });
        var confirmed = FulfillmentRules.ConfirmedAt(f.Seller);

        var result = await f.Update();

        Assert.True(result.IsSuccess, result.Error?.Message);
        var order = f.Seller.Order;
        Assert.Equal(("Trần B", "0912345678", "12 Lê Lợi"),
            (order.RecipientNameSnapshot, order.RecipientPhoneSnapshot, order.AddressDetailSnapshot));
        Assert.Equal("12 Lê Lợi, Phường Thượng Đình, Quận Thanh Xuân, Hà Nội", order.ShippingAddress);
        Assert.Equal("85", order.WardCodeSnapshot);
        Assert.Empty(f.Booking.Updates);
        Assert.Contains(f.Fixture.Orders.Notifications, n => n.UserId == 101);
        // The farm's dispatch deadline still counts from the first confirmation.
        Assert.Equal(confirmed, FulfillmentRules.ConfirmedAt(f.Seller));
    }

    [Fact]
    public async Task Shipping_AlsoCorrectsTheWaybill()
    {
        var f = new Setup();
        f.Ship(f.Seller, "LY1");

        Assert.True((await f.Update()).IsSuccess);

        Assert.Equal(("LY1", "Trần B", "0912345678", "12 Lê Lợi"), Assert.Single(f.Booking.Updates));
    }

    [Theory]
    [InlineData(true, "CONFLICT")]
    [InlineData(false, "UNAVAILABLE")]
    public async Task SecondWaybillFails_NothingChanges(bool refused, string code)
    {
        var f = new Setup();
        f.Ship(f.Seller, "LY1");
        f.Ship(f.AddPart("Pending"), "LY2");
        f.Booking.UpdateAnswers["LY2"] = new CarrierChangeResult("Không sửa được", refused);

        var result = await f.Update();

        Assert.Equal(code, result.Error!.Code);
        Assert.Equal("Số 5", f.Seller.Order.AddressDetailSnapshot);
        Assert.Contains(("LY1", "Nguyễn Văn A", "0987654321", "Số 5"), f.Booking.Updates);
        Assert.Empty(f.Fixture.Orders.Audits);
    }

    [Fact]
    public async Task OneFarmDelivered_IsRefused()
    {
        var f = new Setup();
        f.AddPart("Delivered");
        Assert.Equal("CONFLICT", (await f.Update()).Error!.Code);
    }

    [Theory]
    [InlineData("T", "0912345678", "12 Lê Lợi", "recipientName")]
    [InlineData("Trần B", "12345", "12 Lê Lợi", "phone")]
    [InlineData("Trần B", "0912345678", "abc", "detail")]
    public async Task InvalidField_IsNamed(string name, string phone, string detail, string field)
    {
        var f = new Setup();
        var result = await f.Update(name, phone, detail);
        Assert.Equal("VALIDATION", result.Error!.Code);
        Assert.Equal("Số 5", f.Seller.Order.AddressDetailSnapshot);
        Assert.Contains(field, result.Error.Fields!.Keys);
    }

    [Fact]
    public async Task OtherCustomer_NoChange_AndRepeatedKey_AreRefused()
    {
        var f = new Setup();
        Assert.Equal("NOT_FOUND", (await f.Update(buyer: 999)).Error!.Code);
        Assert.Equal("VALIDATION", (await f.Update("Nguyễn Văn A", "0987654321", "Số 5")).Error!.Code);
        string key = Guid.NewGuid().ToString("D");
        Assert.True((await f.Update(key: key)).IsSuccess);
        Assert.Equal("CONFLICT", (await f.Update(detail: "14 Lê Lợi", key: key)).Error!.Code);
    }

    private sealed class Setup
    {
        private readonly OrderFulfillmentService _service;

        public Setup()
        {
            _service = new OrderFulfillmentService(Fixture.Orders, Fixture.Work, new FulfillmentRules(Fixture.Clock),
                Fixture.Clock, Fixture.Files, Booking);
            var order = Seller.Order;
            order.RecipientNameSnapshot = "Nguyễn Văn A";
            order.RecipientPhoneSnapshot = "0987654321";
            order.AddressDetailSnapshot = "Số 5";
            order.WardCodeSnapshot = "85";
            order.WardNameSnapshot = "Phường Thượng Đình";
            order.DistrictNameSnapshot = "Quận Thanh Xuân";
            order.ProvinceNameSnapshot = "Hà Nội";
        }

        public CommerceFixture Fixture { get; } = new();

        public FakeBooking Booking { get; } = new(ShipmentBookingResult.Unavailable("x"));

        public SellerOrder Seller => Fixture.Seller;

        public SellerOrder AddPart(string status)
        {
            var part = new SellerOrder
            {
                SellerOrderId = 502, Order = Seller.Order, SellerOrderCode = "SO-2", Status = status,
                FarmerProfile = new FarmerProfile { UserId = 103 }
            };
            Seller.Order.SellerOrders.Add(part);
            return part;
        }

        public void Ship(SellerOrder part, string waybill)
        {
            part.Status = "Shipping";
            part.Shipments.Add(new Shipment { TrackingNumber = waybill, ShipmentStatus = "Shipping" });
        }

        public Task<AgriSustain.Application.Common.FeatureResult<UpdateRecipientResult>> Update(string name = "Trần B",
            string phone = "0912345678", string detail = "12 Lê Lợi", long buyer = 102, string? key = null) =>
            _service.UpdateRecipientAsync(buyer, 501, new(name, phone, detail, key ?? Guid.NewGuid().ToString("D")), default);
    }
}
