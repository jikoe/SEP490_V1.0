using AgriSustain.Application.DTOs.Checkout;

namespace AgriSustain.Application.Interfaces;

/// <summary>
/// UC-FAR-06 start shipping: books the seller order's parcel with the configured carrier connection
/// (Goship or GHN); without a waybill the order is not dispatched.
/// </summary>
public interface IShipmentBookingService
{
    /// <summary>Name of the connection the waybill is made with, for the order history and the audit log.</summary>
    string Provider { get; }

    /// <summary>Creates the waybill for the route and delivery method of the order.</summary>
    Task<ShipmentBookingResult> BookAsync(ShipmentBookingRequest request, CancellationToken cancellationToken);

    /// <summary>Best-effort removal of a waybill that could not be saved with the order.</summary>
    Task<bool> CancelAsync(string carrierShipmentId, CancellationToken cancellationToken);

    /// <summary>Corrects who receives a parcel and the street, within the same ward.</summary>
    Task<CarrierChangeResult> UpdateRecipientAsync(string trackingNumber, string name, string phone, string street,
        CancellationToken cancellationToken);

    /// <summary>Asks the carrier to deliver a parcel again after a failed attempt, instead of sending it back.</summary>
    Task<CarrierChangeResult> RedeliverAsync(string trackingNumber, CancellationToken cancellationToken);
}

/// <summary>
/// Error is null when the carrier took the change. <see cref="IsRefused"/>: it answered no; otherwise it gave no usable
/// answer and the same request can be sent again.
/// </summary>
public sealed record CarrierChangeResult(string? Error = null, bool IsRefused = false)
{
    public bool Succeeded => Error is null;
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

    /// <summary>The order or farm data is missing or was refused by the carrier.</summary>
    public static ShipmentBookingResult InvalidData(string error) =>
        new(false, null, null, null, null, error, true);

    public static ShipmentBookingResult Unavailable(string error) =>
        new(false, null, null, null, null, error);
}
