using System.Globalization;
using System.Text.Json;
using AgriSustain.Application.Common;
using AgriSustain.Domain.Entities;

namespace AgriSustain.Application.Services;

/// <summary>
/// System deadlines after the farm has confirmed an order, modelled on the marketplace practice (Shopee): a confirmed
/// order that does not leave the farm in time is cancelled and refunded (GBR-39), and a customer's cancellation request
/// that the farm does not answer in time is approved by the system (BR-CN-02).
/// </summary>
public sealed partial class OrderFulfillmentService
{
    public enum DeadlineOutcome
    {
        None,
        Reminded,
        Cancelled,
    }

    public static string DispatchDeadlineKey(long sellerOrderId) => $"dispatch-deadline:{sellerOrderId}";

    public static string DispatchDeadlineReason(int hours) =>
        $"Nông trại không giao hàng trong {hours} giờ sau khi xác nhận đơn";

    public static string CancelRequestTimeoutKey(long sellerOrderId) => $"cancel-request-timeout:{sellerOrderId}";

    public static string CancelRequestTimeoutReason(int hours) =>
        $"Nông trại không phản hồi yêu cầu hủy trong {hours} giờ nên hệ thống tự đồng ý";

    /// <summary>
    /// GBR-39 for one seller order: before the deadline, remind the farm once (in-system and email); after it,
    /// cancel the farm's order with the same effects as a rejection (held goods released once, no platform fee, one
    /// Pending refund request for the paid share, voucher and point holds released), approve any pending cancellation
    /// request, and notify the customer (MSG186) and the farm. A repeated run never cancels or refunds twice.
    /// </summary>
    public async Task<DeadlineOutcome> EnforceDispatchDeadlineAsync(
        long sellerOrderId,
        CancellationToken cancellationToken
    )
    {
        await unitOfWork.BeginAsync(cancellationToken);
        var order = await repository.LoadForSystemAsync(sellerOrderId, cancellationToken);
        DateTime now = clock.GetUtcNow().UtcDateTime;
        if (order is null || rules.DispatchDeadline(order) is not { } deadline)
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            return DeadlineOutcome.None;
        }

        if (now < deadline)
        {
            string reminderKey = DispatchDeadlineKey(sellerOrderId) + ":reminder";
            if (
                rules.FarmerDispatchReminderHours == 0
                || now < deadline.AddHours(-rules.FarmerDispatchReminderHours)
                || await repository.NotificationKeyExistsAsync(reminderKey + ":InApp", cancellationToken)
            )
            {
                await unitOfWork.RollbackAsync(cancellationToken);
                return DeadlineOutcome.None;
            }

            QueueFarmerNotice(
                order,
                reminderKey,
                "Sắp hết hạn giao hàng",
                $"Đơn hàng {order.SellerOrderCode} đã được xác nhận nhưng chưa giao. Vui lòng bắt đầu giao trước "
                    + $"{VietnamTime(deadline)}. Quá hạn, hệ thống sẽ tự hủy đơn và hoàn tiền cho khách.",
                now
            );
            await repository.SaveFulfillmentAsync(order, unitOfWork, cancellationToken);
            return DeadlineOutcome.Reminded;
        }

        string requestKey = DispatchDeadlineKey(sellerOrderId);
        if (await repository.HasRequestAsync(requestKey, cancellationToken))
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            return DeadlineOutcome.None;
        }

        int hours = rules.FarmerDispatchHours;
        string reason = DispatchDeadlineReason(hours);
        string previous = order.Status;
        decimal? refundedAmount = await CancelBeforeDispatchAsync(
            order,
            order.FarmerProfile.UserId,
            reason,
            requestKey,
            now,
            cancellationToken
        );
        if (refundedAmount is null)
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            throw new InvalidOperationException(FarmerOrderMessages.RefundUnavailable);
        }

        SettleCancelRequest(order, now);
        order.OrderStatusHistories.Add(
            new OrderStatusHistory
            {
                ChangedByUserId = null,
                OldStatus = previous,
                NewStatus = order.Status,
                Reason = reason,
                OccurredAt = now,
            }
        );
        FulfillmentRules.Aggregate(order.Order);
        AddSystemAudit(order, "dispatch-deadline-cancel", requestKey, previous, reason, now);
        await NotifyCustomerOfSystemCancelAsync(order, requestKey, reason, refundedAmount.Value, cancellationToken);
        QueueFarmerNotice(
            order,
            requestKey + ":farmer",
            "Đơn hàng đã tự hủy do quá hạn giao",
            $"Đơn hàng {order.SellerOrderCode} đã bị hệ thống tự hủy vì không được giao trong {hours} giờ sau khi "
                + "xác nhận. Hàng giữ cho đơn đã được trả về lô và khách sẽ được hoàn tiền.",
            now
        );
        await repository.SaveFulfillmentAsync(order, unitOfWork, cancellationToken);
        return DeadlineOutcome.Cancelled;
    }

    /// <summary>
    /// BR-CN-02 for one seller order: when the farm has not answered a customer's cancellation request within
    /// CancelRequestResponseHours, approve it exactly as the farm's Approve would (retail: 100% of the paid share;
    /// pre-order: BR-PRE-05), with the system as the actor, and notify both sides in-system and by e-mail (MSG232).
    /// Nothing happens when the request
    /// was answered, the order has left the farm, or the request is not yet due.
    /// </summary>
    public async Task<DeadlineOutcome> EnforceCancelRequestTimeoutAsync(
        long sellerOrderId,
        CancellationToken cancellationToken
    )
    {
        await unitOfWork.BeginAsync(cancellationToken);
        var order = await repository.LoadForSystemAsync(sellerOrderId, cancellationToken);
        DateTime now = clock.GetUtcNow().UtcDateTime;
        string requestKey = CancelRequestTimeoutKey(sellerOrderId);
        if (
            order is null
            || rules.CancelResponseDeadline(order) is not { } deadline
            || now < deadline
            || await repository.HasRequestAsync(requestKey, cancellationToken)
        )
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            return DeadlineOutcome.None;
        }

        int hours = rules.CancelRequestResponseHours;
        string reason = CancelRequestTimeoutReason(hours);
        string previous = order.Status;
        long farmerUserId = order.FarmerProfile.UserId;
        if (order.Order.IsPreOrder)
        {
            if (await CancelPreOrderAsync(order, farmerUserId, requestKey, now, cancellationToken) is null)
            {
                await unitOfWork.RollbackAsync(cancellationToken);
                return DeadlineOutcome.None;
            }
        }
        else
        {
            decimal refunded = await CancelPaidPartAsync(
                order,
                farmerUserId,
                $"{reason}. Lý do của khách: {order.CancelRequestReason}",
                requestKey,
                now,
                cancellationToken,
                bySystem: true
            );
            // MSG232 goes to the customer in-system and by e-mail, like the farm's notice below.
            QueueCustomerNotice(
                order,
                requestKey + ":customer",
                "Yêu cầu hủy đã được chấp nhận",
                refunded > 0
                    ? $"Nông trại không phản hồi trong {hours} giờ nên hệ thống đã hủy đơn {order.SellerOrderCode} theo yêu cầu của bạn. "
                        + $"Khoản hoàn {refunded:N0} ₫ đang chờ bộ phận Tài chính chuyển về tài khoản đã lưu."
                    : $"Nông trại không phản hồi trong {hours} giờ nên hệ thống đã hủy đơn {order.SellerOrderCode} theo yêu cầu của bạn.",
                now
            );
        }

        FulfillmentRules.Aggregate(order.Order);
        AddSystemAudit(order, "cancel-request-timeout", requestKey, previous, reason, now);
        QueueFarmerNotice(
            order,
            requestKey + ":farmer",
            "Yêu cầu hủy đã được hệ thống chấp nhận",
            $"Bạn không phản hồi yêu cầu hủy đơn {order.SellerOrderCode} trong {hours} giờ nên hệ thống đã tự đồng ý. "
                + "Hàng giữ cho đơn đã được trả về kho.",
            now
        );
        await repository.SaveFulfillmentAsync(order, unitOfWork, cancellationToken);
        return DeadlineOutcome.Cancelled;
    }

    private void AddSystemAudit(SellerOrder order, string action, string requestKey, string previous, string reason,
        DateTime now) =>
        repository.AddAudit(
            new AuditLog
            {
                PerformedByUserId = null,
                EntityType = "SellerOrder",
                EntityId = order.SellerOrderId,
                Action = action,
                TraceId = requestKey,
                OldValue = previous,
                NewValue = JsonSerializer.Serialize(new { order.Status, Reason = reason }),
                OccurredAt = now,
            }
        );

    private async Task NotifyCustomerOfSystemCancelAsync(SellerOrder order, string requestKey, string reason,
        decimal refundedAmount, CancellationToken cancellationToken)
    {
        if (notificationService is not null)
        {
            await notificationService.NotifyRetailCustomerAsync(
                order, "MSG186", requestKey, reason, refundedAmount, cancellationToken);
            return;
        }
        repository.Notify(
            order.Order.BuyerUserId,
            "Đơn hàng đã hủy",
            $"Đơn hàng {order.SellerOrderCode} đã bị hủy. Lý do: {reason}.",
            order.SellerOrderId
        );
    }

    private static string VietnamTime(DateTime utc) =>
        utc.AddHours(7).ToString("HH:mm dd/MM/yyyy", CultureInfo.InvariantCulture);
}
