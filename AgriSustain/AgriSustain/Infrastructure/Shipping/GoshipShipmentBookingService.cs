using System.Globalization;
using AgriSustain.Application.Interfaces;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace AgriSustain.Infrastructure.Shipping;

/// <summary>
/// Creates the Goship waybill of a seller order when the farm starts shipping:
/// POST /rates for the farm → recipient route, pick the rate of the order's delivery method (same rule as checkout),
/// then POST /shipments with that rate. Checkout is prepaid, so COD is 0 and the shop (platform) pays the carrier.
/// </summary>
public sealed class GoshipShipmentBookingService(GoshipClient client, IOptions<GoshipOptions> options,
    ILogger<GoshipShipmentBookingService>? logger = null) : IShipmentBookingService
{
    /// <summary>Goship payer value: 1 = shop pays (the customer already paid the delivery fee at checkout).</summary>
    private const int ShopPays = 1;

    private readonly GoshipOptions _options = options.Value;

    private readonly ILogger _logger = logger ?? NullLogger<GoshipShipmentBookingService>.Instance;

    public string Provider => ShippingOptions.Goship;

    private bool IsEnabled => _options.Enabled && !string.IsNullOrWhiteSpace(_options.AccessToken);

    public async Task<ShipmentBookingResult> BookAsync(ShipmentBookingRequest request,
        CancellationToken cancellationToken)
    {
        if (!IsEnabled)
        {
            return ShipmentBookingResult.Unavailable("Chưa cấu hình kết nối Goship nên chưa tạo được vận đơn.");
        }

        // Pickup: the farm's Goship address from its profile; Goship__PickupLocations is only a fallback.
        string? fromCity = request.From.ProvinceCode;
        string? fromDistrict = request.From.DistrictCode;
        string? fromWard = request.From.WardCode;
        if ((string.IsNullOrWhiteSpace(fromCity) || string.IsNullOrWhiteSpace(fromDistrict))
            && _options.PickupLocations.TryGetValue(
                request.FarmerProfileId.ToString(CultureInfo.InvariantCulture), out var configured))
        {
            fromCity = configured.City;
            fromDistrict = configured.District;
            fromWard = configured.Ward;
        }

        string? missing = Missing(request, fromCity, fromDistrict, fromWard);
        if (missing is not null)
        {
            return ShipmentBookingResult.InvalidData(missing);
        }

        int? weight = GoshipShippingRateProvider.CalculateWeightGrams(request.Lines);
        if (weight is null or <= 0)
        {
            return ShipmentBookingResult.InvalidData(
                "Không tính được khối lượng kiện hàng từ đơn vị bán (chỉ hỗ trợ kg hoặc g) nên chưa tạo được vận đơn.");
        }

        long declared = decimal.ToInt64(decimal.Ceiling(request.DeclaredValue));
        var rates = await client.GetRatesAsync(new GoshipRateRequest(new GoshipShipment(
            new GoshipAddress(fromCity!, fromDistrict!),
            new GoshipAddress(request.To.ProvinceCode!, request.To.DistrictCode!),
            new GoshipParcel(0, declared, _options.ParcelWidth, _options.ParcelHeight, _options.ParcelLength,
                weight.Value))), cancellationToken);
        if (rates is null)
        {
            return ShipmentBookingResult.Unavailable(
                "Không lấy được báo giá vận chuyển từ Goship. Vui lòng thử lại sau.");
        }

        var rate = GoshipShippingRateProvider.SelectRate(rates, request.DeliveryMethod);
        string? rateId = rate?.Id;
        if (string.IsNullOrWhiteSpace(rateId))
        {
            return ShipmentBookingResult.InvalidData(
                "Goship hiện không có dịch vụ vận chuyển phù hợp cho tuyến và phương thức giao của đơn này.");
        }

        var result = await client.CreateShipmentAsync(new GoshipCreateShipmentRequest(new GoshipNewShipment(
            rateId,
            ShopPays,
            request.OrderCode,
            new GoshipContactAddress(request.From.Name, request.From.Phone, request.From.Street,
                fromCity!, fromDistrict!, Blank(fromWard)),
            new GoshipContactAddress(request.To.Name, request.To.Phone, request.To.Street,
                request.To.ProvinceCode!, request.To.DistrictCode!, Blank(request.To.WardCode)),
            new GoshipShipmentParcel(0, declared, _options.ParcelWidth, _options.ParcelHeight,
                _options.ParcelLength, weight.Value, Blank(request.Note)))), cancellationToken);

        if (result.Created)
        {
            var shipment = result.Shipment!;
            // The carrier code may come later (Goship sends "NULL" until then, always in the sandbox):
            // the Goship code (GS...) then identifies the waybill; Goship search?code= finds it by either.
            string tracking = GoshipClient.Present(shipment.TrackingNumber) ?? shipment.Id!;
            _logger.LogInformation("Goship shipment {Id} ({Tracking}) created for {OrderCode}.",
                shipment.Id, tracking, request.OrderCode);
            return ShipmentBookingResult.Booked(shipment.Id!, tracking,
                shipment.Carrier ?? rate!.CarrierName, shipment.Fee ?? rate!.TotalFee);
        }

        if (result.Shipment?.Id is { } failedId)
        {
            // The carrier refused the shipment Goship saved; remove it so the farm can try again cleanly.
            await client.DeleteShipmentAsync(failedId, CancellationToken.None);
        }

        string detail = string.IsNullOrWhiteSpace(result.Error) ? "" : $" Chi tiết: {result.Error}";
        return result.HttpStatus == 422
            ? ShipmentBookingResult.InvalidData("Goship từ chối thông tin vận đơn." + detail)
            : ShipmentBookingResult.Unavailable("Không tạo được vận đơn Goship. Vui lòng thử lại sau." + detail);
    }

    public Task<bool> CancelAsync(string carrierShipmentId, CancellationToken cancellationToken) =>
        client.DeleteShipmentAsync(carrierShipmentId, cancellationToken);

    /// <summary>Not offered through this connection, so the customer is sent to support instead of a silent mismatch.</summary>
    public Task<CarrierChangeResult> UpdateRecipientAsync(string trackingNumber, string name, string phone,
        string street, CancellationToken cancellationToken) =>
        Task.FromResult(new CarrierChangeResult(
            $"Đơn đã giao cho đơn vị vận chuyển và không sửa được qua hệ thống. Vui lòng liên hệ hỗ trợ, kèm mã vận đơn {trackingNumber}.",
            IsRefused: true));

    public Task<CarrierChangeResult> RedeliverAsync(string trackingNumber, CancellationToken cancellationToken) =>
        Task.FromResult(new CarrierChangeResult(
            $"Kết nối Goship chưa hỗ trợ yêu cầu giao lại qua hệ thống. Vui lòng liên hệ Goship, kèm mã vận đơn {trackingNumber}.",
            IsRefused: true));

    private static string? Missing(ShipmentBookingRequest request, string? fromCity, string? fromDistrict,
        string? fromWard)
    {
        if (string.IsNullOrWhiteSpace(fromCity) || string.IsNullOrWhiteSpace(fromDistrict))
        {
            return "Nông trại chưa cài đặt địa chỉ lấy hàng (tỉnh/quận theo danh mục Goship) trong Hồ sơ nên chưa tạo được vận đơn.";
        }
        // Goship answers 422 for a waybill without the ward of either party.
        if (string.IsNullOrWhiteSpace(fromWard))
        {
            return "Địa chỉ lấy hàng của nông trại chưa có phường/xã theo danh mục Goship. Vui lòng cập nhật trong Hồ sơ.";
        }
        if (string.IsNullOrWhiteSpace(request.From.Phone))
        {
            return "Tài khoản nông trại chưa có số điện thoại để đơn vị vận chuyển liên hệ lấy hàng.";
        }
        if (string.IsNullOrWhiteSpace(request.To.ProvinceCode) || string.IsNullOrWhiteSpace(request.To.DistrictCode))
        {
            return "Đơn hàng không có mã tỉnh/quận của địa chỉ nhận theo danh mục Goship nên chưa tạo được vận đơn.";
        }
        if (string.IsNullOrWhiteSpace(request.To.WardCode))
        {
            return "Đơn hàng không có mã phường/xã của địa chỉ nhận theo danh mục Goship nên chưa tạo được vận đơn.";
        }
        if (string.IsNullOrWhiteSpace(request.To.Phone))
        {
            return "Đơn hàng không có số điện thoại người nhận nên chưa tạo được vận đơn.";
        }
        return null;
    }

    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
