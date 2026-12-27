using AgriSustain.Application.Interfaces;
using AgriSustain.Application.Interfaces.Repositories;
using AgriSustain.Domain.Entities;
using Microsoft.Extensions.Configuration;

namespace AgriSustain.Application.Services.Orders;

/// <summary>
/// GBR-33: a retail order the RetailCustomer never confirmed as received is completed by the system on the day after
/// the waiting period (default 3 days) counted from its delivery time, like a marketplace that releases the seller's
/// money on day 4. The delivery time of a parcel with a waybill is the one reported by the carrier (Goship); until then
/// the order is never completed by the system. Older parcels without a waybill use the later of the dispatch and the
/// expected delivery date quoted at checkout.
/// </summary>
public sealed class OrderAutoCompleteService(IOrderAutoCompleteRepository repository,
    IUseCaseUnitOfWork unitOfWork, TimeProvider clock, IConfiguration? configuration = null)
{
    public const string SystemReceiptReason = "Hệ thống tự hoàn tất: người mua chưa xác nhận sau thời gian chờ";
    private const int PageSize = 50, MaxPerRun = 25;

    /// <summary>Days after delivery before the system completes the order (Orders:AutoCompleteDaysAfterDelivery).</summary>
    public int WaitingDays => Math.Max(1, configuration?.GetValue("Orders:AutoCompleteDaysAfterDelivery", 3) ?? 3);

    /// <summary>
    /// The latest time a live farm parcel of the order was delivered. Null while the carrier has not reported the
    /// delivery of a waybill, or a receivable farm part has no dispatch time.
    /// </summary>
    public static DateTime? DeliveredMoment(Order order)
    {
        var farms = order.SellerOrders
            .Where(seller => seller.Status is "Shipping" or "InTransit" or "Delivered" or "Received")
            .ToList();
        if (farms.Count == 0 || farms.Any(seller => seller.Shipments.Count == 0))
        {
            return null;
        }

        var times = farms.SelectMany(seller => seller.Shipments)
            .Select(shipment => DeliveredAt(shipment, order.ExpectedDeliveryDate)).ToList();
        return times.Any(time => time is null) ? null : times.Max();
    }

    private static DateTime? DeliveredAt(Shipment shipment, DateTime? expected) =>
        shipment.TrackingNumber is not null ? shipment.DeliveredAt
        : shipment.ShippedAt is { } shippedAt && expected > shippedAt ? expected
        : shipment.ShippedAt;

    /// <summary>
    /// The order could be confirmed by the RetailCustomer now (same checks as Confirm Received, including no open
    /// complaint or refusal at the door) and its waiting period after delivery has ended.
    /// </summary>
    public static bool IsDue(Order order, DateTime now, int waitingDays) =>
        order.OrderType == "Retail"
        && OrderTrackingService.CanConfirmReceipt(order)
        && !OrderTrackingService.HasOpenComplaint(order)
        && DeliveredMoment(order) is { } deliveredAt
        && deliveredAt.AddDays(waitingDays) <= now;

    /// <summary>
    /// Completes up to 25 due orders in one transaction: delivered farm parts and the order become Completed with
    /// the receipt time (so the 48-hour complaint window and the payout wait start now), a status-history row records
    /// the system as the actor, and the RetailCustomer gets an in-system notice.
    /// </summary>
    /// <returns>Number of orders completed.</returns>
    public async Task<int> CompleteDueOrdersAsync(CancellationToken cancellationToken)
    {
        await using var transaction = await unitOfWork.BeginAsync(cancellationToken);
        DateTime now = clock.GetUtcNow().UtcDateTime;
        int days = WaitingDays;
        DateTime cutoff = now.AddDays(-days);
        int completed = 0;
        long afterOrderId = 0;
        while (completed < MaxPerRun)
        {
            var page = await repository.ShippedRetailOrdersAsync(cutoff, afterOrderId, PageSize, cancellationToken);
            foreach (var order in page)
            {
                afterOrderId = order.OrderId;
                if (completed >= MaxPerRun || !IsDue(order, now, days))
                {
                    continue;
                }

                OrderTrackingService.ApplyReceipt(order, null, now, SystemReceiptReason);
                repository.AddNotification(new Notification
                {
                    UserId = order.BuyerUserId,
                    Title = "Đơn hàng đã tự động hoàn tất",
                    Content = $"Đơn hàng #{order.OrderCode} đã được giao từ {days} ngày trước nhưng bạn chưa xác nhận "
                        + "đã nhận hàng, nên hệ thống đã chuyển đơn sang Hoàn thành. Nếu có vấn đề với sản phẩm, "
                        + "bạn vẫn có thể gửi khiếu nại trong 48 giờ tới.",
                    NotificationType = "Order",
                    DeliveryChannel = "InApp",
                    DeliveryStatus = "Sent",
                    RelatedRecordType = "Order",
                    RelatedRecordId = order.OrderId,
                    SentAt = now
                });
                completed++;
            }

            if (page.Count < PageSize)
            {
                break;
            }
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return completed;
    }
}
