using AgriSustain.Application.DTOs.Orders;

namespace AgriSustain.Application.Interfaces;

/// <summary>Reads the delivery status of a waybill from the shipping carrier (Goship or GHN).</summary>
public interface ICarrierTrackingService
{
    /// <summary>False when no carrier connection is configured; there is then nothing to synchronise.</summary>
    bool IsEnabled { get; }

    /// <summary>
    /// Status of the waybill; NotFound when the carrier answered but has no such code, null when it could not be
    /// reached. Neither is a cancellation: the order is left as it is.
    /// </summary>
    Task<CarrierTracking?> GetAsync(string trackingNumber, CancellationToken cancellationToken);

    /// <summary>All milestones of the waybill for display, or null when the carrier could not be reached.</summary>
    Task<ShipmentJourneyDto?> GetJourneyAsync(string trackingNumber, CancellationToken cancellationToken);
}

/// <summary>What the carrier status means for the order.</summary>
public enum CarrierDeliveryState
{
    /// <summary>Waiting for pickup, delayed, stored or unknown: nothing changes.</summary>
    Waiting,

    /// <summary>The goods are moving; a parcel that failed before is being delivered again.</summary>
    Moving,
    Delivered,

    /// <summary>One delivery attempt failed; the carrier may try again or return the goods.</summary>
    Failed,
    Returned,
    Cancelled,
    Lost,

    /// <summary>The carrier has no such waybill, e.g. it was deleted there (Goship deletes instead of cancelling).</summary>
    NotFound,
}

/// <summary>Carrier status; OccurredAt (UTC) is the carrier's own time for it when given.</summary>
/// <param name="Provider">Who reported it, for the order history.</param>
public sealed record CarrierTracking(CarrierDeliveryState State, string StatusText, DateTime? OccurredAt,
    string Provider = "Goship");
