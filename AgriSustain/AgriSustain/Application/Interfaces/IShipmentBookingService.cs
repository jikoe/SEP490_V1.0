using AgriSustain.Application.DTOs.Checkout;

namespace AgriSustain.Application.Interfaces;

/// <summary>
/// UC-FAR-06 start shipping: books the seller order's parcel with the shipping carrier (Goship POST /shipments)
/// ; without a waybill the order is not dispatched.
/// </summary>
public interface IShipmentBookingService
{
    /// <summary>Quotes the route again, picks the rate of the order's delivery method and creates the waybill.</summary>
    Task<ShipmentBookingResult> BookAsync(ShipmentBookingRequest request, CancellationToken cancellationToken);

    /// <summary>Best-effort removal of a waybill that could not be saved with the order.</summary>
    Task<bool> CancelAsync(string carrierShipmentId, CancellationToken cancellationToken);
}

/// <summary>One party of the waybill. Codes are the Goship catalog codes saved with the farm and the order.</summary>
public sealed record ShipmentParty(
    string Name,
    string Phone,
    string Street,
    string? ProvinceCode,
    string? DistrictCode,
    string? WardCode);

/// <summary>Parcel of one seller order: its lines give the weight, the subtotal is the declared value.</summary>
public sealed record ShipmentBookingRequest(
    long FarmerProfileId,
    string OrderCode,
    ShipmentParty From,
    ShipmentParty To,
    IReadOnlyList<ShippingPackageLine> Lines,
    decimal DeclaredValue,
    string DeliveryMethod,
    string? Note);

/// <summary>
/// Succeeded with the carrier's tracking number, or an error message for the farm.
/// <see cref="IsDataError"/> marks missing or invalid order/farm data; otherwise the carrier was unavailable and the
/// farm can try again.
/// </summary>
public sealed record ShipmentBookingResult(
    bool Succeeded,
    string? CarrierShipmentId,
    string? TrackingNumber,
    string? CarrierName,
    decimal? Fee,
    string? Error,
    bool IsDataError = false)
{
    public static ShipmentBookingResult Booked(string carrierShipmentId, string trackingNumber,
        string? carrierName, decimal? fee) =>
        new(true, carrierShipmentId, trackingNumber, carrierName, fee, null);

    /// <summary>The order or farm data is missing or was refused by Goship.</summary>
    public static ShipmentBookingResult InvalidData(string error) =>
        new(false, null, null, null, null, error, true);

    public static ShipmentBookingResult Unavailable(string error) =>
        new(false, null, null, null, null, error);
}
