using AgriSustain.Application.DTOs.Checkout;
using AgriSustain.Application.Interfaces;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace AgriSustain.Infrastructure.Shipping;

/// <summary>
/// Quotes one parcel per farm through GHN. The quote is an order preview: GHN's fee API also prices routes that it
/// then refuses to book, which would only show after the customer has paid.
/// </summary>
public sealed class GhnShippingRateProvider(GhnClient client, GhnAddressResolver addresses, IOptions<GhnOptions> ghn,
    IOptions<GoshipOptions> shipping, TimeProvider clock, ILogger<GhnShippingRateProvider>? logger = null)
    : IShippingRateProvider
{
    private const string OverWeight = "WEIGHT_IS_OVER_LIMIT";

    /// <summary>A quote needs a phone number but no real one.</summary>
    private const string QuotePhone = "0900000000";

    private readonly ILogger _logger = logger ?? NullLogger<GhnShippingRateProvider>.Instance;

    private readonly GoshipOptions _options = shipping.Value;

    public int EstimatedDeliveryDays(string deliveryMethod) => deliveryMethod == "Standard"
        ? _options.EstimatedStandardDeliveryDays
        : _options.EstimatedFreshExpressDeliveryDays;

    /// <summary>
    /// Only the farm's own address counts. The configured Goship locations are stand-ins for its sandbox: GHN would
    /// send the shipper there.
    /// </summary>
    public bool HasPickupAddress(long farmerProfileId, ShippingPickup? pickup) =>
        !string.IsNullOrWhiteSpace(pickup?.ProvinceCode) && !string.IsNullOrWhiteSpace(pickup.DistrictCode)
        && !string.IsNullOrWhiteSpace(pickup.WardCode);

    /// <returns>
    /// The fee; IsSupported false when GHN has no such place, the parcel is too heavy or an express delivery would
    /// arrive too late; null (cause logged) when no fee could be obtained.
    /// </returns>
    public async Task<ShippingRateResult?> GetRateAsync(ShippingRateRequest request,
        CancellationToken cancellationToken)
    {
        if (!ghn.Value.IsConfigured)
        {
            _logger.LogWarning("GHN has no token or shop; no delivery fee was quoted.");
            return null;
        }

        if (request.Pickup is not { } pickup || !HasPickupAddress(request.FarmerProfileId, pickup))
        {
            _logger.LogWarning("Farmer profile {FarmerProfileId} has no pickup address with a ward.",
                request.FarmerProfileId);
            return null;
        }
        if (string.IsNullOrWhiteSpace(request.Recipient.ProvinceCode)
            || string.IsNullOrWhiteSpace(request.Recipient.DistrictCode))
        {
            return null;
        }
        if (GoshipShippingRateProvider.CalculateWeightGrams(request.Lines) is not (> 0 and { } grams))
        {
            _logger.LogWarning("Parcel weight for farmer profile {FarmerProfileId} could not be derived from the selling units.",
                request.FarmerProfileId);
            return null;
        }

        var from = await addresses.ResolveAsync(pickup.ProvinceCode, pickup.DistrictCode, pickup.WardCode,
            cancellationToken);
        var to = await addresses.ResolveAsync(request.Recipient.ProvinceCode, request.Recipient.DistrictCode,
            request.Recipient.WardCode, cancellationToken);
        if (from.Address is null || to.Address is null)
        {
            string? unknown = from.NotFound ?? to.NotFound;
            if (unknown is not null)
            {
                _logger.LogWarning("GHN has no place matching {Place}.", unknown);
            }
            return to.NotFound is not null ? new ShippingRateResult(false, null) : null;
        }

        bool express = request.DeliveryMethod != "Standard";
        if (to.Address.Ward is null)
        {
            // Without a ward there is no arrival date to check an express delivery against.
            return express ? new ShippingRateResult(false, null)
                : await FeeAsync(from.Address, to.Address, grams, request.DeclaredValue, cancellationToken);
        }

        var quote = await client.PreviewAsync(GhnParcel.Order(null, null,
            new ShipmentParty("Nông trại", QuotePhone, from.Address.Ward!, null, null, null), from.Address,
            new ShipmentParty("Khách hàng", QuotePhone, to.Address.Ward, null, null, null), to.Address,
            grams, request.DeclaredValue, _options), cancellationToken);
        if (quote.Data?.TotalFee is not { } fee)
        {
            return quote.ErrorCode == OverWeight ? new ShippingRateResult(false, null) : null;
        }
        return express && !ArrivesInTime(quote.Data.ExpectedDeliveryTime)
            ? new ShippingRateResult(false, null)
            : new ShippingRateResult(true, fee);
    }

    private async Task<ShippingRateResult?> FeeAsync(GhnAddress from, GhnAddress to, int grams, decimal declaredValue,
        CancellationToken cancellationToken)
    {
        var fee = await client.GetFeeAsync(new GhnFeeRequest(from.DistrictId, from.WardCode!, to.DistrictId,
            GhnParcel.ServiceType(grams), grams, _options.ParcelLength, _options.ParcelWidth, _options.ParcelHeight,
            GhnParcel.Insurance(declaredValue), GhnParcel.Items(grams, _options)), cancellationToken);
        return fee.Data is { } data ? new ShippingRateResult(true, data.Total)
            : fee.ErrorCode == OverWeight ? new ShippingRateResult(false, null) : null;
    }

    /// <summary>GHN has no separate express service; its own arrival date decides (Vietnamese calendar days).</summary>
    private bool ArrivesInTime(DateTimeOffset? expected)
    {
        var vietnam = TimeSpan.FromHours(7);
        return expected is { } arrival
            && (arrival.ToOffset(vietnam).Date - clock.GetUtcNow().ToOffset(vietnam).Date).Days
                <= _options.EstimatedFreshExpressDeliveryDays;
    }
}
