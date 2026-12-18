using AgriSustain.Application.Common;
using AgriSustain.Application.DTOs.Orders;

namespace AgriSustain.Application.Interfaces.Services;

public interface IOrderTrackingService
{
    Task<Result<PagedResponse<OrderSummaryDto>>> GetOrderHistoryAsync(
        OrderQuery query, CancellationToken cancellationToken);

    Task<Result<OrderDetailDto>> GetOrderDetailAsync(
        long orderId, CancellationToken cancellationToken);

    Task<Result<OrderDetailDto>> GetOrderDetailByCodeAsync(
        string orderCode, CancellationToken cancellationToken);

    /// <summary>The buyer confirms every farm parcel of the order that is out for delivery was received.</summary>
    Task<Result<string>> ConfirmReceivedAsync(
        long orderId, CancellationToken cancellationToken);

    /// <summary>
    /// The buyer confirms one farm's parcel was received (<paramref name="sellerOrderId"/>), or every parcel out for
    /// delivery when it is null. The order becomes Completed once no farm part still waits for the buyer.
    /// </summary>
    Task<Result<string>> ConfirmReceivedAsync(
        long orderId, long? sellerOrderId, CancellationToken cancellationToken);
}
