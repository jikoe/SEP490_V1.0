using AgriSustain.Application.Interfaces;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace AgriSustain.Infrastructure.Shipping;

/// <summary>
/// Creates the GHN waybill of a seller order when the farm starts shipping. Checkout is prepaid, so COD is 0 and the
/// platform's GHN shop pays the carrier.
/// </summary>
public sealed class GhnShipmentBookingService(GhnClient client, GhnAddressResolver addresses, IOptions<GhnOptions> ghn,
    IOptions<GoshipOptions> shipping, ILogger<GhnShipmentBookingService>? logger = null) : IShipmentBookingService
{
    public const string CarrierName = "Giao Hàng Nhanh";

    private readonly ILogger _logger = logger ?? NullLogger<GhnShipmentBookingService>.Instance;

    public string Provider => ShippingOptions.Ghn;

    public async Task<ShipmentBookingResult> BookAsync(ShipmentBookingRequest request,
        CancellationToken cancellationToken)
    {
        if (!ghn.Value.IsConfigured)
        {
            return ShipmentBookingResult.Unavailable("Chưa cấu hình kết nối GHN nên chưa tạo được vận đơn.");
        }

        // No stand-in for a missing pickup address: the shipper would go to the wrong place.
        string? missing = string.IsNullOrWhiteSpace(request.From.ProvinceCode)
                || string.IsNullOrWhiteSpace(request.From.DistrictCode)
                ? "Nông trại chưa cài đặt địa chỉ lấy hàng trong Hồ sơ nên chưa tạo được vận đơn."
            : string.IsNullOrWhiteSpace(request.From.WardCode)
                ? "Địa chỉ lấy hàng của nông trại chưa có phường/xã. Vui lòng cập nhật trong Hồ sơ."
            : string.IsNullOrWhiteSpace(request.From.Phone)
                ? "Tài khoản nông trại chưa có số điện thoại để đơn vị vận chuyển liên hệ lấy hàng."
            : string.IsNullOrWhiteSpace(request.To.ProvinceCode) || string.IsNullOrWhiteSpace(request.To.DistrictCode)
                || string.IsNullOrWhiteSpace(request.To.WardCode)
                ? "Đơn hàng không có đủ mã tỉnh, quận và phường/xã của địa chỉ nhận nên chưa tạo được vận đơn."
            : string.IsNullOrWhiteSpace(request.To.Phone)
                ? "Đơn hàng không có số điện thoại người nhận nên chưa tạo được vận đơn."
            : null;
        if (missing is not null)
        {
            return ShipmentBookingResult.InvalidData(missing);
        }
        if (GoshipShippingRateProvider.CalculateWeightGrams(request.Lines) is not (> 0 and { } grams))
        {
            return ShipmentBookingResult.InvalidData(
                "Không tính được khối lượng kiện hàng từ đơn vị bán (chỉ hỗ trợ kg hoặc g) nên chưa tạo được vận đơn.");
        }

        var from = await addresses.ResolveAsync(request.From.ProvinceCode!, request.From.DistrictCode!,
            request.From.WardCode, cancellationToken);
        var to = await addresses.ResolveAsync(request.To.ProvinceCode!, request.To.DistrictCode!, request.To.WardCode,
            cancellationToken);
        if (from.NotFound is not null)
        {
            return ShipmentBookingResult.InvalidData(
                $"GHN không có địa chỉ lấy hàng tương ứng với {from.NotFound}. Vui lòng cập nhật trong Hồ sơ.");
        }
        if (to.NotFound is not null)
        {
            return ShipmentBookingResult.InvalidData(
                $"GHN không có địa chỉ nhận tương ứng với {to.NotFound} nên chưa tạo được vận đơn.");
        }
        if (from.Address is null || to.Address is null)
        {
            return ShipmentBookingResult.Unavailable("Không lấy được danh mục địa chỉ của GHN. Vui lòng thử lại sau.");
        }

        // The order code makes a retry after a lost answer return the same waybill instead of a second one.
        var result = await client.CreateAsync(GhnParcel.Order(request.OrderCode,
            string.IsNullOrWhiteSpace(request.Note) ? null : request.Note.Trim(),
            request.From, from.Address, request.To, to.Address, grams, request.DeclaredValue, shipping.Value),
            cancellationToken);
        if (result.Data?.OrderCode is { Length: > 0 } code)
        {
            _logger.LogInformation("GHN waybill {Code} created for {OrderCode}.", code, request.OrderCode);
            return ShipmentBookingResult.Booked(code, code, CarrierName, result.Data.TotalFee);
        }

        string detail = string.IsNullOrWhiteSpace(result.Message) ? "" : $" Chi tiết: {result.Message}";
        return result.IsRefused
            ? ShipmentBookingResult.InvalidData("GHN từ chối thông tin vận đơn." + detail)
            : ShipmentBookingResult.Unavailable("Không tạo được vận đơn GHN. Vui lòng thử lại sau." + detail);
    }

    public Task<bool> CancelAsync(string carrierShipmentId, CancellationToken cancellationToken) =>
        client.CancelAsync(carrierShipmentId, cancellationToken);

    /// <summary>GHN allows this until the parcel is delivered or on its way back.</summary>
    public async Task<CarrierChangeResult> UpdateRecipientAsync(string trackingNumber, string name, string phone,
        string street, CancellationToken cancellationToken)
    {
        var result = await client.UpdateRecipientAsync(trackingNumber, name, phone, street, cancellationToken);
        if (result.Succeeded)
        {
            _logger.LogInformation("GHN waybill {Code}: recipient corrected.", trackingNumber);
            return new();
        }
        return result.IsRefused
            ? new($"Đơn vị vận chuyển không còn cho sửa vận đơn {trackingNumber}. Vui lòng liên hệ hỗ trợ.", IsRefused: true)
            : new("Chưa cập nhật được sang đơn vị vận chuyển nên thông tin nhận hàng chưa thay đổi. Vui lòng thử lại sau.");
    }

    /// <summary>GHN takes this only while the parcel waits in its warehouse or waits to be returned.</summary>
    public async Task<CarrierChangeResult> RedeliverAsync(string trackingNumber, CancellationToken cancellationToken)
    {
        var (accepted, message) = await client.RedeliverAsync(trackingNumber, cancellationToken);
        if (accepted == true)
        {
            _logger.LogInformation("GHN waybill {Code}: delivery requested again.", trackingNumber);
            return new();
        }
        return accepted is null
            ? new("Chưa gửi được yêu cầu giao lại sang GHN. Vui lòng thử lại sau.")
            : new("GHN chưa nhận yêu cầu giao lại: kiện phải đang ở kho GHN hoặc đang chờ trả."
                + (string.IsNullOrWhiteSpace(message) ? "" : $" Chi tiết: {message}"), IsRefused: true);
    }
}
