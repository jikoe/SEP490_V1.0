using AgriSustain.Application.DTOs.Orders;
using AgriSustain.Application.Interfaces;
using Microsoft.Extensions.Options;

namespace AgriSustain.Infrastructure.Shipping;

/// <summary>Maps GHN order statuses to what they mean for the order.</summary>
public sealed class GhnTrackingService(GhnClient client, IOptions<GhnOptions> options) : ICarrierTrackingService
{
    /// <summary>GHN answers 400 with this text, not 404, for a code its shop does not have.</summary>
    private const string UnknownOrder = "không tồn tại";

    private const string Created = "ready_to_pick";

    public bool IsEnabled => options.Value.IsConfigured;

    public async Task<CarrierTracking?> GetAsync(string trackingNumber, CancellationToken cancellationToken)
    {
        var (answered, order) = await FindAsync(trackingNumber, cancellationToken);
        if (!answered)
        {
            return null;
        }
        if (order is null)
        {
            return new CarrierTracking(CarrierDeliveryState.NotFound, "Không tìm thấy vận đơn", null,
                ShippingOptions.Ghn);
        }
        var time = (order.Log ?? []).Where(item => item.Status == order.Status).Max(item => item.UpdatedDate);
        return new CarrierTracking(State(order.Status), Text(order.Status), time?.UtcDateTime, ShippingOptions.Ghn);
    }

    public async Task<ShipmentJourneyDto?> GetJourneyAsync(string trackingNumber, CancellationToken cancellationToken)
    {
        var (answered, order) = await FindAsync(trackingNumber, cancellationToken);
        if (!answered)
        {
            return null;
        }
        if (order is null)
        {
            return new ShipmentJourneyDto(trackingNumber, ShipmentJourneyDto.NotFound, null, null, null, null, false, []);
        }

        string code = order.OrderCode ?? trackingNumber;
        // GHN's log starts with the first change, so the creation is added.
        var events = (order.Log ?? []).Where(item => item.Status != Created)
            .OrderBy(item => item.UpdatedDate ?? DateTimeOffset.MaxValue)
            .Select(item => new ShipmentJourneyEventDto(Text(item.Status), null, item.UpdatedDate))
            .Prepend(new ShipmentJourneyEventDto(Text(Created), null, order.CreatedDate))
            .ToList();
        return new ShipmentJourneyDto(code, ShipmentJourneyDto.Ready, GhnShipmentBookingService.CarrierName, code,
            options.Value.TrackingUrl + Uri.EscapeDataString(code), Text(order.Status), false, events);
    }

    /// <summary>Answered is false when GHN is off or gave no answer; Order is null when it has no such waybill.</summary>
    private async Task<(bool Answered, GhnOrderDetail? Order)> FindAsync(string trackingNumber,
        CancellationToken cancellationToken)
    {
        if (!IsEnabled)
        {
            return (false, null);
        }
        var result = await client.GetDetailAsync(trackingNumber, cancellationToken);
        bool unknown = result.Status == 400
            && result.Message?.Contains(UnknownOrder, StringComparison.OrdinalIgnoreCase) == true;
        return (unknown || result.Data?.Status is not null, result.Data);
    }

    private static CarrierDeliveryState State(string? status) => status switch
    {
        "picked" or "storing" or "sorting" or "transporting" or "delivering" or "money_collect_delivering" =>
            CarrierDeliveryState.Moving,
        "delivered" => CarrierDeliveryState.Delivered,
        // GHN decides between another attempt and a return; until the goods are back the delivery has failed.
        "delivery_fail" or "waiting_to_return" or "return" or "return_transporting" or "return_sorting"
            or "returning" or "return_fail" or "exception" => CarrierDeliveryState.Failed,
        "returned" => CarrierDeliveryState.Returned,
        "cancel" => CarrierDeliveryState.Cancelled,
        "lost" or "damage" or "scrap" => CarrierDeliveryState.Lost,
        _ => CarrierDeliveryState.Waiting,
    };

    private static string Text(string? status) => status switch
    {
        Created => "Đã tạo vận đơn, chờ lấy hàng",
        "picking" => "Shipper đang đến lấy hàng",
        "money_collect_picking" => "Đang thu tiền người gửi",
        "picked" => "Đã lấy hàng",
        "storing" => "Hàng đang ở kho",
        "transporting" => "Đang luân chuyển",
        "sorting" => "Đang phân loại",
        "delivering" => "Đang giao hàng",
        "money_collect_delivering" => "Đang thu tiền người nhận",
        "delivered" => "Đã giao hàng",
        "delivery_fail" => "Giao không thành công",
        "waiting_to_return" => "Chờ trả hàng",
        "return" => "Trả hàng",
        "return_transporting" => "Đang luân chuyển hàng trả",
        "return_sorting" => "Đang phân loại hàng trả",
        "returning" => "Đang trả hàng",
        "return_fail" => "Trả hàng không thành công",
        "returned" => "Đã trả hàng về nông trại",
        "cancel" => "Đã hủy vận đơn",
        "exception" => "Đơn gặp sự cố, GHN đang xử lý",
        "lost" => "Hàng bị thất lạc",
        "damage" => "Hàng bị hư hỏng",
        "scrap" => "Hàng đã bị tiêu hủy",
        _ => $"Trạng thái {status}",
    };
}
