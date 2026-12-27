using AgriSustain.Application.Interfaces;
using Microsoft.Extensions.Options;

namespace AgriSustain.Infrastructure.Shipping;

/// <summary>Maps Goship shipment status codes (900–919, 1000) to what they mean for the order.</summary>
public sealed class GoshipTrackingService(GoshipClient client, IOptions<GoshipOptions> options)
    : ICarrierTrackingService
{
    private const int DeliveredCode = 905;

    public bool IsEnabled => options.Value.Enabled && !string.IsNullOrWhiteSpace(options.Value.AccessToken);

    public async Task<CarrierTracking?> GetAsync(string trackingNumber, CancellationToken cancellationToken)
    {
        if (!IsEnabled)
        {
            return null;
        }

        // The search also matches our own order_id, so only the shipment carrying this waybill code counts.
        var found = await client.FindShipmentsAsync(trackingNumber, cancellationToken);
        if (found is null)
        {
            return null;
        }

        var shipment = found.FirstOrDefault(item =>
            string.Equals(item.Id, trackingNumber, StringComparison.OrdinalIgnoreCase)
            || string.Equals(item.CarrierCode, trackingNumber, StringComparison.OrdinalIgnoreCase));
        if (shipment is null)
        {
            return new CarrierTracking(CarrierDeliveryState.NotFound, "Không tìm thấy vận đơn", null);
        }

        var history = shipment.History ?? [];
        var state = State(shipment.StatusCode, history);
        int eventCode = state == CarrierDeliveryState.Delivered ? DeliveredCode : shipment.StatusCode;
        long? time = history.Where(item => item.Status == eventCode && item.UpdatedTime > 0)
            .Select(item => (long?)item.UpdatedTime).Max();
        return new CarrierTracking(state, shipment.StatusText ?? $"Mã trạng thái {shipment.StatusCode}",
            time is { } seconds ? DateTimeOffset.FromUnixTimeSeconds(seconds).UtcDateTime : null);
    }

    private static CarrierDeliveryState State(int code, IReadOnlyList<GoshipShipmentEvent> history) => code switch
    {
        903 or 904 or 919 => CarrierDeliveryState.Moving,
        DeliveredCode => CarrierDeliveryState.Delivered,
        906 => CarrierDeliveryState.Failed,
        907 or 908 => CarrierDeliveryState.Returned,
        // Reconciliation and completion follow both a delivery and a return; the history tells which.
        909 or 910 or 911 or 912 or 913 =>
            history.Any(item => item.Status is 907 or 908) ? CarrierDeliveryState.Returned
            : history.Any(item => item.Status == DeliveredCode) ? CarrierDeliveryState.Delivered
            : CarrierDeliveryState.Waiting,
        914 or 1000 => CarrierDeliveryState.Cancelled,
        917 => CarrierDeliveryState.Lost,
        _ => CarrierDeliveryState.Waiting,
    };
}
