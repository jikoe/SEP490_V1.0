using AgriSustain.Application.Interfaces;

namespace AgriSustain.UnitTests;

/// <summary>Carrier stand-in returning a fixed booking result, so unit tests never call Goship.</summary>
internal sealed class FakeBooking(ShipmentBookingResult result) : IShipmentBookingService
{
    public string Provider { get; init; } = "Goship";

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

    public List<(string Waybill, string Name, string Phone, string Street)> Updates { get; } = [];

    public List<string> Redeliveries { get; } = [];

    public CarrierChangeResult RedeliveryAnswer { get; set; } = new();

    public Task<CarrierChangeResult> RedeliverAsync(string trackingNumber, CancellationToken cancellationToken)
    {
        Redeliveries.Add(trackingNumber);
        return Task.FromResult(RedeliveryAnswer);
    }

    /// <summary>Answer per waybill; the others take the change.</summary>
    public Dictionary<string, CarrierChangeResult> UpdateAnswers { get; } = [];

    public Task<CarrierChangeResult> UpdateRecipientAsync(string trackingNumber, string name, string phone,
        string street, CancellationToken cancellationToken)
    {
        Updates.Add((trackingNumber, name, phone, street));
        return Task.FromResult(UpdateAnswers.GetValueOrDefault(trackingNumber) ?? new CarrierChangeResult());
    }
}
