using System.Globalization;
using System.Text.Json;
using AgriSustain.Application.Interfaces;
using AgriSustain.Domain.Entities;

namespace AgriSustain.Application.Services;

/// <summary>Applies the carrier's delivery status (Goship) to a dispatched seller order.</summary>
public sealed partial class OrderFulfillmentService
{
    /// <summary>
    /// Updates one shipment from the carrier status. Delivered only records the delivery time: the order stays
    /// Shipping until the customer confirms or GBR-33 completes it. A failed attempt sets DeliveryFailed and is undone
    /// when the carrier delivers again. Returned, cancelled or lost parcels also open a complaint for Customer
    /// Support, who decides the refund; stock is not restored here. A status already applied changes nothing.
    /// </summary>
    /// <returns>True when the order changed.</returns>
    public async Task<bool> ApplyCarrierStatusAsync(
        long sellerOrderId,
        string trackingNumber,
        CarrierTracking tracking,
        CancellationToken cancellationToken
    )
    {
        if (tracking.State is CarrierDeliveryState.Waiting or CarrierDeliveryState.NotFound)
        {
            return false;
        }

        await unitOfWork.BeginAsync(cancellationToken);
        // Reloaded in the transaction: the customer, farm or support may have acted since the carrier was asked.
        var order = await repository.LoadForSystemAsync(sellerOrderId, cancellationToken);
        var shipment = order?.Shipments.FirstOrDefault(x => x.TrackingNumber == trackingNumber);
        if (
            order is null
            || shipment is null
            || order.B2bcontractId.HasValue
            || !(FulfillmentRules.IsShipping(order.Status) || order.Status == "DeliveryFailed")
            || shipment.ShipmentStatus is not ("InTransit" or "Shipping" or "Failed")
        )
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            return false;
        }

        bool openTicket = order.DisputeTickets.Any(x => x.IsAwaitingDecision || x.TicketStatus == "Reviewing");
        string? shipmentStatus = tracking.State switch
        {
            CarrierDeliveryState.Moving => "InTransit",
            CarrierDeliveryState.Delivered => "Delivered",
            CarrierDeliveryState.Failed => "Failed",
            CarrierDeliveryState.Returned => "Returned",
            CarrierDeliveryState.Cancelled => "Cancelled",
            CarrierDeliveryState.Lost => "Lost",
            _ => null,
        };
        bool sameStatus = shipmentStatus == shipment.ShipmentStatus
            || shipmentStatus == "InTransit" && shipment.ShipmentStatus == "Shipping";
        // A failure already under review is settled by Customer Support, not by a later delivery attempt.
        bool underReview = openTicket && order.Status == "DeliveryFailed"
            && tracking.State is CarrierDeliveryState.Moving or CarrierDeliveryState.Delivered;
        if (shipmentStatus is null || sameStatus || underReview)
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            return false;
        }

        DateTime now = clock.GetUtcNow().UtcDateTime;
        string previous = order.Status;
        shipment.ShipmentStatus = shipmentStatus;
        if (tracking.State == CarrierDeliveryState.Delivered)
        {
            // Never outside dispatch..now, so a wrong carrier clock cannot complete the order early.
            shipment.DeliveredAt = tracking.OccurredAt is { } at && at <= now && at >= shipment.ShippedAt ? at : now;
        }
        order.Status = tracking.State switch
        {
            CarrierDeliveryState.Moving or CarrierDeliveryState.Delivered => "Shipping",
            CarrierDeliveryState.Returned => "Returned",
            _ => "DeliveryFailed",
        };

        string outcome = tracking.State switch
        {
            CarrierDeliveryState.Moving => "đang được giao lại",
            CarrierDeliveryState.Delivered => "đã giao thành công",
            CarrierDeliveryState.Failed => "giao không thành công",
            CarrierDeliveryState.Returned => "được chuyển hoàn về nông trại",
            CarrierDeliveryState.Lost => "bị thất lạc",
            _ => "đã bị hủy vận đơn",
        };
        string reason = $"{tracking.Provider} báo kiện hàng {outcome} (vận đơn {trackingNumber}: {tracking.StatusText})";
        reason = reason[..Math.Min(reason.Length, 500)];

        bool needsSupport = tracking.State is CarrierDeliveryState.Returned or CarrierDeliveryState.Cancelled
            or CarrierDeliveryState.Lost;
        if (needsSupport && !openTicket)
        {
            // In the customer's name: the refund support may decide on is theirs.
            order.DisputeTickets.Add(new DisputeTicket
            {
                SubmittedByUserId = order.Order.BuyerUserId,
                DisputeReason = "DeliveryIssue",
                Description = $"Hệ thống tự tạo. {reason}.",
                TicketStatus = "Open",
                CreatedAt = now,
            });
        }
        if (needsSupport || tracking.State == CarrierDeliveryState.Failed)
        {
            await repository.NotifySupportAsync(sellerOrderId,
                $"Đơn {order.SellerOrderCode}: {reason}. "
                    + (needsSupport ? "Vui lòng theo dõi và xử lý."
                        : "Vào mục Giao thất bại để sửa địa chỉ hoặc yêu cầu giao lại."), cancellationToken);
        }

        order.OrderStatusHistories.Add(new OrderStatusHistory
        {
            ChangedByUserId = null,
            OldStatus = previous,
            NewStatus = order.Status,
            Reason = reason,
            OccurredAt = now,
        });
        if (order.Status != previous)
        {
            FulfillmentRules.Aggregate(order.Order);
        }

        string key = string.Create(CultureInfo.InvariantCulture,
            $"carrier:{shipment.ShipmentId}:{shipmentStatus}:{now:yyyyMMddHHmmss}");
        repository.AddAudit(new AuditLog
        {
            PerformedByUserId = null,
            EntityType = "SellerOrder",
            EntityId = sellerOrderId,
            Action = "carrier-status",
            TraceId = key,
            OldValue = previous,
            NewValue = JsonSerializer.Serialize(new
            {
                order.Status, ShipmentStatus = shipmentStatus, trackingNumber, tracking.StatusText, tracking.OccurredAt,
            }),
            OccurredAt = now,
        });

        if (tracking.State != CarrierDeliveryState.Moving)
        {
            string next = tracking.State switch
            {
                CarrierDeliveryState.Delivered =>
                    "Vui lòng bấm Đã nhận hàng nếu bạn đã nhận; nếu chưa nhận được, hãy liên hệ hỗ trợ ngay.",
                CarrierDeliveryState.Failed =>
                    "Đơn vị vận chuyển có thể giao lại hoặc chuyển hoàn. Vui lòng kiểm tra số điện thoại và địa chỉ trong chi tiết đơn, hoặc liên hệ hỗ trợ.",
                _ => "Bộ phận hỗ trợ sẽ xem xét và xử lý hoàn tiền cho bạn.",
            };
            QueueCustomerNotice(order, key + ":customer", "Cập nhật giao hàng",
                $"Đơn hàng {order.SellerOrderCode}: kiện hàng {outcome}. {next}", now);
            QueueFarmerNotice(order, key + ":farmer", "Cập nhật giao hàng",
                $"Đơn hàng {order.SellerOrderCode}: {reason}."
                    + (needsSupport ? " Bộ phận hỗ trợ sẽ xem xét vụ việc." : ""), now);
        }

        await repository.SaveFulfillmentAsync(order, unitOfWork, cancellationToken);
        return true;
    }

    /// <summary>
    /// Tells Customer Support, once per waybill, that the carrier no longer knows it. The order itself does not change:
    /// support finds out whether the parcel is on its way.
    /// </summary>
    /// <returns>True when support was told now.</returns>
    public async Task<bool> ReportMissingWaybillAsync(
        long sellerOrderId,
        string trackingNumber,
        CancellationToken cancellationToken
    )
    {
        string key = $"carrier-missing:{trackingNumber}";
        if (await repository.HasRequestAsync(key, cancellationToken))
        {
            return false;
        }

        await unitOfWork.BeginAsync(cancellationToken);
        var order = await repository.LoadForSystemAsync(sellerOrderId, cancellationToken);
        if (
            order is null
            || !(FulfillmentRules.IsShipping(order.Status) || order.Status == "DeliveryFailed")
            || !order.Shipments.Any(x => x.TrackingNumber == trackingNumber
                && x.ShipmentStatus is "InTransit" or "Shipping" or "Failed")
        )
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            return false;
        }

        await repository.NotifySupportAsync(sellerOrderId,
            $"Đơn {order.SellerOrderCode}: đơn vị vận chuyển không còn vận đơn {trackingNumber}, có thể vận đơn đã bị xóa. "
                + "Đơn chưa thay đổi trạng thái; vui lòng kiểm tra với nông trại và đơn vị vận chuyển.",
            cancellationToken);
        repository.AddAudit(new AuditLog
        {
            PerformedByUserId = null,
            EntityType = "SellerOrder",
            EntityId = sellerOrderId,
            Action = "carrier-waybill-missing",
            TraceId = key,
            OldValue = order.Status,
            NewValue = JsonSerializer.Serialize(new { order.Status, trackingNumber }),
            OccurredAt = clock.GetUtcNow().UtcDateTime,
        });
        await repository.SaveFulfillmentAsync(order, unitOfWork, cancellationToken);
        return true;
    }
}
