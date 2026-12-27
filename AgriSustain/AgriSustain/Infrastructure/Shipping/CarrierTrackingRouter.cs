using AgriSustain.Application.DTOs.Orders;
using AgriSustain.Application.Interfaces;
using Microsoft.Extensions.Options;

namespace AgriSustain.Infrastructure.Shipping;

/// <summary>
/// Finds a waybill at whichever configured carrier has it, so orders dispatched before the carrier was changed are
/// still followed. The carrier in use is asked first; the format of a code does not tell whose it is.
/// </summary>
public sealed class CarrierTrackingRouter : ICarrierTrackingService
{
    private readonly ICarrierTrackingService[] _carriers;

    public CarrierTrackingRouter(GoshipTrackingService goship, GhnTrackingService ghn,
        IOptions<ShippingOptions> options)
    {
        _carriers = options.Value.UsesGhn ? [ghn, goship] : [goship, ghn];
    }

    public bool IsEnabled => _carriers.Any(carrier => carrier.IsEnabled);

    public Task<CarrierTracking?> GetAsync(string trackingNumber, CancellationToken cancellationToken) =>
        FirstAsync(carrier => carrier.GetAsync(trackingNumber, cancellationToken),
            tracking => tracking.State == CarrierDeliveryState.NotFound);

    public Task<ShipmentJourneyDto?> GetJourneyAsync(string trackingNumber, CancellationToken cancellationToken) =>
        FirstAsync(carrier => carrier.GetJourneyAsync(trackingNumber, cancellationToken),
            journey => journey.Availability == ShipmentJourneyDto.NotFound);

    /// <summary>"Not found" only when every carrier said so; null as soon as one of them could not be asked.</summary>
    private async Task<T?> FirstAsync<T>(Func<ICarrierTrackingService, Task<T?>> ask, Func<T, bool> isNotFound)
        where T : class
    {
        T? notFound = null;
        bool unanswered = false;
        foreach (var carrier in _carriers.Where(carrier => carrier.IsEnabled))
        {
            var answer = await ask(carrier);
            if (answer is null)
            {
                unanswered = true;
            }
            else if (!isNotFound(answer))
            {
                return answer;
            }
            else
            {
                notFound ??= answer;
            }
        }
        return unanswered ? null : notFound;
    }
}
