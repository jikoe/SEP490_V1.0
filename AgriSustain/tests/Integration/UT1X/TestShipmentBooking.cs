using AgriSustain.Application.Interfaces;

namespace AgriSustain.IntegrationTests;

/// <summary>Offline carrier stand-in: every parcel gets its own waybill (tracking numbers are unique in SQL).</summary>
public sealed class TestShipmentBooking : IShipmentBookingService
{
    public Task<ShipmentBookingResult> BookAsync(ShipmentBookingRequest request, CancellationToken cancellationToken)
    {
        string code = "GS" + Guid.NewGuid().ToString("N")[..10].ToUpperInvariant();
        return Task.FromResult(ShipmentBookingResult.Booked(code, code, "Test carrier", 20000));
    }

    public Task<bool> CancelAsync(string carrierShipmentId, CancellationToken cancellationToken) =>
        Task.FromResult(true);
}
