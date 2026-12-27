namespace AgriSustain.Application.DTOs.Orders;

/// <summary>What the carrier (Goship or GHN) currently says about one waybill.</summary>
/// <param name="Availability">Ready, NotFound (the carrier has no such waybill) or Unavailable (it did not answer).</param>
/// <param name="CarrierCode">The carrier's own code; null until the carrier accepted the waybill.</param>
/// <param name="NotSentToCarrier">The waybill is only saved at Goship; the carrier does not know it yet.</param>
public sealed record ShipmentJourneyDto(
    string TrackingNumber,
    string Availability,
    string? CarrierName,
    string? CarrierCode,
    string? TrackingUrl,
    string? StatusText,
    bool NotSentToCarrier,
    IReadOnlyList<ShipmentJourneyEventDto> Events)
{
    public const string Ready = "Ready", NotFound = "NotFound", Unavailable = "Unavailable";
}

/// <summary>One milestone reported by the carrier, oldest first.</summary>
public sealed record ShipmentJourneyEventDto(string Status, string? Description, DateTimeOffset? OccurredAt);
