using AgriSustain.Application.DTOs.Orders;
using AgriSustain.Application.Interfaces;
using Microsoft.Extensions.Options;

namespace AgriSustain.Infrastructure.Shipping;

/// <summary>Maps Goship shipment status codes (900–919, 1000) to what they mean for the order.</summary>
public sealed class GoshipTrackingService(GoshipClient client, IOptions<GoshipOptions> options)
    : ICarrierTrackingService
{
    /// <summary>900 "Đơn mới": saved at Goship, not sent to the carrier.</summary>
    private const int SavedCode = 900;
    private const int DeliveredCode = 905;

    public bool IsEnabled => options.Value.Enabled && !string.IsNullOrWhiteSpace(options.Value.AccessToken);

    public async Task<CarrierTracking?> GetAsync(string trackingNumber, CancellationToken cancellationToken)
    {
        var (answered, shipment) = await FindAsync(trackingNumber, cancellationToken);
        if (!answered)
        {
            return null;
        }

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

    public async Task<ShipmentJourneyDto?> GetJourneyAsync(string trackingNumber, CancellationToken cancellationToken)
    {
        var (answered, shipment) = await FindAsync(trackingNumber, cancellationToken);
        if (!answered)
        {
            return null;
        }

        if (shipment is null)
        {
            return new ShipmentJourneyDto(trackingNumber, ShipmentJourneyDto.NotFound, null, null, null, null, false, []);
        }

        var events = (shipment.History ?? []).OrderBy(item => item.UpdatedTime ?? long.MaxValue)
            .Select(item => new ShipmentJourneyEventDto(
                GoshipClient.Present(item.StatusText) ?? $"Mã trạng thái {item.Status}",
                GoshipClient.Present(item.Description),
                item.UpdatedTime is > 0 and { } seconds ? DateTimeOffset.FromUnixTimeSeconds(seconds) : null))
            .ToList();
        // Goship may repeat its own code here before the carrier gives one.
        string? carrierCode = string.Equals(shipment.CarrierCode, shipment.Id, StringComparison.OrdinalIgnoreCase)
            ? null : GoshipClient.Present(shipment.CarrierCode);
        // Without a carrier code Goship may still build a link, ending in "order_code=NULL".
        string? url = carrierCode is null ? null : GoshipClient.Present(shipment.TrackingUrl);
        return new ShipmentJourneyDto(
            shipment.Id ?? trackingNumber,
            ShipmentJourneyDto.Ready,
            GoshipClient.Present(shipment.CarrierName),
            carrierCode,
            Uri.TryCreate(url, UriKind.Absolute, out var link) && link.Scheme is "https" or "http" ? url : null,
            GoshipClient.Present(shipment.StatusText),
            shipment.StatusCode == SavedCode,
            events);
    }

    /// <summary>Answered is false when Goship is off or gave no answer; Shipment is null when it has no such waybill.</summary>
    private async Task<(bool Answered, GoshipTrackedShipment? Shipment)> FindAsync(
        string trackingNumber, CancellationToken cancellationToken)
    {
        if (!IsEnabled)
        {
            return (false, null);
        }

        // The search also matches our own order_id, so only the shipment carrying this waybill code counts.
        var found = await client.FindShipmentsAsync(trackingNumber, cancellationToken);
        return (found is not null, found?.FirstOrDefault(item =>
            string.Equals(item.Id, trackingNumber, StringComparison.OrdinalIgnoreCase)
            || string.Equals(item.CarrierCode, trackingNumber, StringComparison.OrdinalIgnoreCase)));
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
