using AgriSustain.Application.Common;
using AgriSustain.Application.DTOs.Orders;
using AgriSustain.Application.Interfaces;

namespace AgriSustain.Application.Services.Orders;

/// <summary>Delivery journey of a farm part, read live from the carrier for its buyer or its farm.</summary>
public sealed class ShipmentJourneyService(IOrderRepository orders, ICarrierTrackingService carrier)
{
    /// <returns>One journey per waybill (empty without a waybill); not found for anyone else's order.</returns>
    public async Task<Result<IReadOnlyList<ShipmentJourneyDto>>> GetAsync(
        long userId, long sellerOrderId, CancellationToken cancellationToken)
    {
        var waybills = await orders.WaybillsForPartyAsync(userId, sellerOrderId, cancellationToken);
        if (waybills is null)
        {
            return Result<IReadOnlyList<ShipmentJourneyDto>>.FailureResult(
                new Error("ORDER_NOT_FOUND", "Không tìm thấy đơn hàng.", "NotFound"));
        }

        var journeys = new List<ShipmentJourneyDto>();
        foreach (string waybill in waybills)
        {
            journeys.Add(await carrier.GetJourneyAsync(waybill, cancellationToken)
                ?? new ShipmentJourneyDto(waybill, ShipmentJourneyDto.Unavailable, null, null, null, null, false, []));
        }

        return Result<IReadOnlyList<ShipmentJourneyDto>>.SuccessResult(journeys);
    }
}
