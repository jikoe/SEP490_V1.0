using AgriSustain.Application.Interfaces;

namespace AgriSustain.UnitTests;

/// <summary>Carrier stand-in returning a fixed booking result, so unit tests never call Goship.</summary>
internal sealed class FakeBooking(ShipmentBookingResult result) : IShipmentBookingService
{
    public List<ShipmentBookingRequest> Requests { get; } = [];

    public List<string> Cancelled { get; } = [];

    public Task<ShipmentBookingResult> BookAsync(ShipmentBookingRequest request,
        CancellationToken cancellationToken)
    {
        Requests.Add(request);
        return Task.FromResult(result);
    }

    public Task<bool> CancelAsync(string carrierShipmentId, CancellationToken cancellationToken)
    {
        Cancelled.Add(carrierShipmentId);
        return Task.FromResult(true);
    }
}
