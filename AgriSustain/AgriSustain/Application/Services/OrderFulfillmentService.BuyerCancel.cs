using AgriSustain.Application.Common;
using AgriSustain.Application.DTOs.Orders;
using AgriSustain.Application.Services.PreOrders;
using AgriSustain.Domain.Entities;

namespace AgriSustain.Application.Services;

/// <summary>
/// UC-RC-04 customer cancellation, using the same release / fee reversal / Finance refund steps as a farm rejection:
/// unpaid order → cancelled at once; paid and not yet confirmed by the farm → that farm part is cancelled at once
/// with a full refund request; confirmed or preparing → a request the farm approves or declines (dispatching declines
/// it); handed to delivery → not cancellable.
/// </summary>
public sealed partial class OrderFulfillmentService
{
    public async Task<FeatureResult<BuyerCancelResult>> BuyerCancelAsync(
        long buyerId,
        long sellerOrderId,
        BuyerCancelRequest request,
        CancellationToken cancellationToken
    )
    {
        var reason = request?.Reason?.Trim() ?? "";
        if (request is null || !Guid.TryParseExact(request.RequestKey, "D", out _))
        {
            return FeatureResult<BuyerCancelResult>.Fail("VALIDATION", FarmerOrderMessages.InvalidAction);
        }
        if (reason.Length is < 3 or > 500)
        {
            return FeatureResult<BuyerCancelResult>.Fail("VALIDATION", "Vui lòng chọn hoặc nhập lý do hủy (3–500 ký tự).");
        }

        await unitOfWork.BeginAsync(cancellationToken);
        var parts = await repository.LoadBuyerPartsAsync(buyerId, sellerOrderId, cancellationToken);
        var target = parts.FirstOrDefault(x => x.SellerOrderId == sellerOrderId);
        if (target is null)
        {
            return FeatureResult<BuyerCancelResult>.Fail("NOT_FOUND", "Không tìm thấy đơn hàng.");
        }
        if (await repository.HasRequestAsync(request.RequestKey!, cancellationToken))
        {
            return FeatureResult<BuyerCancelResult>.Fail("CONFLICT", FarmerOrderMessages.Stale);
        }

        var now = clock.GetUtcNow().UtcDateTime;
        var order = target.Order;
        var mode = RetailCancelRules.Mode(order, target);
        BuyerCancelResult result;
        switch (mode)
        {
            case RetailCancelRules.Unpaid:
                foreach (var part in parts.Where(x => x.Status == "PendingPayment"))
                {
                    ReleaseUndispatchedGoods(part, now);
                    foreach (var item in part.OrderItems)
                    {
                        item.ItemStatus = "Cancelled";
                    }
                    History(part, buyerId, "Cancelled", $"Khách hủy đơn chưa thanh toán: {reason}", now);
                    part.Status = "Cancelled";
                    if (fees is not null)
                    {
                        await fees.ReverseCancelledAsync(part.SellerOrderId, cancellationToken);
                    }
                    await repository.ReleasePurchaseHoldsAsync(part, cancellationToken);
                }
                FinancePaymentRules.ExpireSePayRequest(order);
                order.OrderStatus = "Cancelled";
                result = new BuyerCancelResult("Cancelled",
                    $"Đã hủy đơn {order.OrderCode}. Đơn chưa thanh toán nên không phát sinh hoàn tiền. "
                    + "Nếu bạn đã lỡ chuyển khoản, hãy liên hệ hỗ trợ để được hoàn tiền.", 0);
                break;

            case RetailCancelRules.Cancel:
                var refunded = await CancelPaidPartAsync(target, buyerId, $"Khách hủy đơn: {reason}",
                    request.RequestKey!, now, cancellationToken);
                result = new BuyerCancelResult("Cancelled",
                    refunded > 0
                        ? $"Đã hủy phần đơn {target.SellerOrderCode}. Khoản hoàn {AgriSustain.Application.Services.PreOrders.PreOrderRules.Vnd(refunded)} đang chờ bộ phận Tài chính chuyển về tài khoản đã lưu."
                        : $"Đã hủy phần đơn {target.SellerOrderCode}.", refunded);
                repository.Notify(target.FarmerProfile.UserId, "Khách đã hủy đơn",
                    $"Khách hàng đã hủy đơn {target.SellerOrderCode} trước khi bạn xác nhận. Lý do: {reason}. "
                    + "Hàng giữ cho đơn đã được trả lại kho.", target.SellerOrderId);
                break;

            case RetailCancelRules.PreOrderRequest:
                await repository.LoadPreOrderCampaignsAsync(target, cancellationToken);
                if (PreOrderCancelRequest.Item(target) is not { } preOrderItem)
                {
                    return FeatureResult<BuyerCancelResult>.Fail("CONFLICT", "Không tìm thấy thông tin đơn đặt trước.");
                }
                var preview = PreOrderCancelRequest.Preview(order, preOrderItem, PreOrderRules.VietnamToday(clock.GetUtcNow()));
                target.CancelRequestStatus = SellerOrder.CancelRequested;
                target.CancelRequestReason = reason;
                target.CancelRequestedAt = now;
                target.CancelRespondedAt = null;
                History(target, buyerId, target.Status, $"Khách yêu cầu hủy đơn đặt trước: {reason}", now);
                repository.Notify(target.FarmerProfile.UserId, "Khách yêu cầu hủy đơn đặt trước",
                    $"Khách hàng yêu cầu hủy đơn đặt trước {target.SellerOrderCode} đã phân bổ. Lý do: {reason}. "
                    + $"Nếu đồng ý: khách được hoàn {preview.Percent}% tiền hàng và phí giao ({AgriSustain.Application.Services.PreOrders.PreOrderRules.Vnd(preview.Refund)}), "
                    + $"bạn được bồi hoàn {AgriSustain.Application.Services.PreOrders.PreOrderRules.Vnd(preview.Compensation)}, hàng đã phân bổ trả về kho đặt trước để phân bổ cho đơn khác. "
                    + "Vào Xử lý đơn hàng để đồng ý hoặc từ chối.", target.SellerOrderId);
                result = new BuyerCancelResult("Requested",
                    $"Đã gửi yêu cầu hủy đơn đặt trước {order.OrderCode}. Nếu nông trại đồng ý, bạn được hoàn "
                    + $"{preview.Percent}% tiền hàng và phí giao ({AgriSustain.Application.Services.PreOrders.PreOrderRules.Vnd(preview.Refund)}); bạn sẽ nhận thông báo khi có kết quả.",
                    0);
                break;

            case RetailCancelRules.Request:
                target.CancelRequestStatus = SellerOrder.CancelRequested;
                target.CancelRequestReason = reason;
                target.CancelRequestedAt = now;
                target.CancelRespondedAt = null;
                History(target, buyerId, target.Status, $"Khách yêu cầu hủy: {reason}", now);
                repository.Notify(target.FarmerProfile.UserId, "Khách yêu cầu hủy đơn",
                    $"Khách hàng yêu cầu hủy đơn {target.SellerOrderCode}. Lý do: {reason}. "
                    + "Vào Xử lý đơn hàng để đồng ý (hoàn tiền cho khách) hoặc từ chối.", target.SellerOrderId);
                result = new BuyerCancelResult("Requested",
                    $"Đã gửi yêu cầu hủy đơn {target.SellerOrderCode}. Nông trại đã xác nhận đơn nên cần nông trại "
                    + "đồng ý; bạn sẽ nhận thông báo khi có kết quả.", 0);
                break;

            default:
                return FeatureResult<BuyerCancelResult>.Fail("CONFLICT",
                    target.CancelRequestStatus == SellerOrder.CancelRequested
                        ? "Bạn đã gửi yêu cầu hủy, đang chờ nông trại phản hồi."
                        : target.CancelRequestStatus == SellerOrder.CancelDeclined
                            ? "Nông trại đã từ chối yêu cầu hủy của đơn này."
                            : "Đơn đã giao cho đơn vị vận chuyển hoặc đã kết thúc nên không thể hủy. "
                              + "Bạn có thể khiếu nại sau khi nhận hàng.");
        }

        FulfillmentRules.Aggregate(order);
        repository.AddAudit(new AuditLog
        {
            PerformedByUserId = buyerId, EntityType = "SellerOrder", EntityId = target.SellerOrderId,
            Action = mode is RetailCancelRules.Request or RetailCancelRules.PreOrderRequest ? "BuyerCancelRequest" : "BuyerCancel",
            TraceId = request.RequestKey, NewValue = reason, OccurredAt = now
        });
        await repository.SaveFulfillmentAsync(target, unitOfWork, cancellationToken);
        return FeatureResult<BuyerCancelResult>.Ok(result);
    }

    public async Task<FeatureResult<SellerOrderResponse>> RespondCancelRequestAsync(
        long farmerUserId,
        long sellerOrderId,
        CancelRequestDecision decision,
        CancellationToken cancellationToken
    )
    {
        if (decision is null || !Guid.TryParseExact(decision.RequestKey, "D", out _)
            || decision.Note?.Length > 500 || !decision.Approve && string.IsNullOrWhiteSpace(decision.Note))
        {
            return Fail("VALIDATION", decision is { Approve: false }
                ? "Vui lòng nhập lý do từ chối yêu cầu hủy." : FarmerOrderMessages.InvalidAction);
        }

        await unitOfWork.BeginAsync(cancellationToken);
        if (!await repository.IsApprovedFarmerAsync(farmerUserId, cancellationToken))
        {
            return Fail("FORBIDDEN", FarmerOrderMessages.FarmerNotApproved);
        }
        var order = await repository.LoadOwnedContextAsync(farmerUserId, sellerOrderId, cancellationToken);
        if (order is null)
        {
            return Fail("NOT_FOUND", FarmerOrderMessages.ForbiddenOrder);
        }
        if (await repository.HasRequestAsync(decision.RequestKey!, cancellationToken))
        {
            return Fail("CONFLICT", FarmerOrderMessages.Stale);
        }
        if (order.CancelRequestStatus != SellerOrder.CancelRequested || !FulfillmentRules.IsBeforeShipping(order.Status))
        {
            return Fail("CONFLICT", "Không còn yêu cầu hủy nào đang chờ cho đơn này.");
        }

        var now = clock.GetUtcNow().UtcDateTime;
        var note = decision.Note?.Trim();
        if (decision.Approve && order.Order.IsPreOrder)
        {
            var cancelled = await CancelPreOrderAsync(order, farmerUserId, decision.RequestKey!, now, cancellationToken);
            if (cancelled is null)
            {
                return Fail("CONFLICT", "Không tìm thấy thông tin đơn đặt trước.");
            }
        }
        else if (decision.Approve)
        {
            var refunded = await CancelPaidPartAsync(order, farmerUserId,
                $"Đồng ý yêu cầu hủy của khách: {order.CancelRequestReason}", decision.RequestKey!, now,
                cancellationToken);
            repository.Notify(order.Order.BuyerUserId, "Yêu cầu hủy đã được đồng ý",
                refunded > 0
                    ? $"Nông trại đã đồng ý hủy đơn {order.SellerOrderCode}. Khoản hoàn {AgriSustain.Application.Services.PreOrders.PreOrderRules.Vnd(refunded)} đang chờ bộ phận Tài chính chuyển về tài khoản đã lưu."
                    : $"Nông trại đã đồng ý hủy đơn {order.SellerOrderCode}.", order.SellerOrderId);
        }
        else
        {
            order.CancelRequestStatus = SellerOrder.CancelDeclined;
            order.CancelRespondedAt = now;
            History(order, farmerUserId, order.Status, $"Từ chối yêu cầu hủy: {note}", now);
            repository.Notify(order.Order.BuyerUserId, "Yêu cầu hủy bị từ chối",
                $"Nông trại không đồng ý hủy đơn {order.SellerOrderCode}. Lý do: {note}. Đơn vẫn tiếp tục được giao.",
                order.SellerOrderId);
        }

        FulfillmentRules.Aggregate(order.Order);
        repository.AddAudit(new AuditLog
        {
            PerformedByUserId = farmerUserId, EntityType = "SellerOrder", EntityId = order.SellerOrderId,
            Action = decision.Approve ? "ApproveCancelRequest" : "DeclineCancelRequest",
            TraceId = decision.RequestKey, NewValue = note, OccurredAt = now
        });
        await repository.SaveFulfillmentAsync(order, unitOfWork, cancellationToken);
        return FeatureResult<SellerOrderResponse>.Ok(repository.Map(order));
    }

    /// <summary>
    /// UC-RC-09: approving the cancel request of an allocated pre-order. The goods go back to the campaign's hold, the
    /// refund follows BR-PRE-05 (90% of the goods plus the delivery fee, 100% when rescheduled or late) and the
    /// compensation kept for the Farmer is recorded for UC-FIN-04.
    /// </summary>
    private async Task<PreOrderCancelRequest.Outcome?> CancelPreOrderAsync(SellerOrder order, long actorId,
        string requestKey, DateTime now, CancellationToken cancellationToken)
    {
        await repository.LoadPreOrderCampaignsAsync(order, cancellationToken);
        if (PreOrderCancelRequest.Item(order) is not { } item)
        {
            return null;
        }
        var parent = order.Order;
        var account = await repository.LoadPaymentContextAsync(order, cancellationToken);
        var outcome = PreOrderCancelRequest.Approve(parent, item, account, actorId,
            $"Nông trại đồng ý yêu cầu hủy đơn đặt trước: {order.CancelRequestReason}",
            PreOrderRules.VietnamToday(clock.GetUtcNow()), now);
        order.CancelRequestStatus = SellerOrder.CancelApproved;
        order.CancelRespondedAt = now;
        if (fees is not null)
        {
            await fees.ReverseCancelledAsync(order.SellerOrderId, cancellationToken);
        }
        repository.AddAudit(new AuditLog
        {
            PerformedByUserId = actorId, EntityType = "Order", EntityId = parent.OrderId, Action = "PreOrderCancel",
            OldValue = "ReadyToShip", TraceId = requestKey + ":preorder", OccurredAt = now,
            NewValue = System.Text.Json.JsonSerializer.Serialize(new
            {
                parent.OrderCode, outcome.Percent, outcome.Refund, outcome.Compensation,
                PreOrderCampaignId = outcome.CampaignId, order.FarmerProfileId
            })
        });
        var unit = item.UnitSnapshot;
        repository.Notify(parent.BuyerUserId, "Yêu cầu hủy đơn đặt trước đã được đồng ý",
            $"Nông trại đã đồng ý hủy đơn đặt trước {parent.OrderCode}. Yêu cầu hoàn {AgriSustain.Application.Services.PreOrders.PreOrderRules.Vnd(outcome.Refund)} "
            + $"({outcome.Percent}% tiền hàng và phí giao) đang chờ bộ phận Tài chính chuyển về tài khoản đã lưu"
            + (account is null ? "; bạn chưa có tài khoản nhận hoàn mặc định, vui lòng cập nhật." : "."),
            order.SellerOrderId);
        repository.Notify(order.FarmerProfile.UserId, "Đã hủy đơn đặt trước theo yêu cầu",
            $"Đơn đặt trước {parent.OrderCode} đã hủy. {item.Quantity:0.###} {unit} đã trả về kho đặt trước "
            + $"(phân bổ lại cho đơn khác trong Phân bổ hàng). Bồi hoàn cho nông trại: {AgriSustain.Application.Services.PreOrders.PreOrderRules.Vnd(outcome.Compensation)}.",
            order.SellerOrderId);
        return outcome;
    }

    /// <summary>Same steps as a farm rejection of a paid order: release stock, drop fees, request the refund.</summary>
    private async Task<decimal> CancelPaidPartAsync(SellerOrder order, long actorId, string reason, string requestKey,
        DateTime now, CancellationToken cancellationToken, bool bySystem = false)
    {
        var previous = order.Status;
        ReleaseUndispatchedGoods(order, now);
        order.Cancel(reason);
        if (order.CancelRequestStatus == SellerOrder.CancelRequested)
        {
            order.CancelRequestStatus = SellerOrder.CancelApproved;
            order.CancelRespondedAt = now;
        }
        if (fees is not null)
        {
            await fees.ReverseCancelledAsync(order.SellerOrderId, cancellationToken);
        }
        decimal refunded = 0;
        if (refundService is not null)
        {
            await refundService.RefundSellerShareOnceAsync(order, actorId, reason, requestKey, now, cancellationToken);
            refunded = refundService.GetPendingAmount(order);
        }
        await repository.ReleasePurchaseHoldsAsync(order, cancellationToken);
        order.OrderStatusHistories.Add(new OrderStatusHistory
        {
            ChangedByUserId = bySystem ? null : actorId, OldStatus = previous, NewStatus = order.Status,
            Reason = reason[..Math.Min(reason.Length, 500)], OccurredAt = now
        });
        return refunded;
    }

    /// <summary>A pending request is approved by a farm rejection and declined once the farm hands the order over.</summary>
    private void SettleCancelRequest(SellerOrder order, DateTime now)
    {
        if (order.CancelRequestStatus != SellerOrder.CancelRequested)
        {
            return;
        }
        if (order.Status is "Cancelled" or "Rejected")
        {
            order.CancelRequestStatus = SellerOrder.CancelApproved;
            order.CancelRespondedAt = now;
        }
        else if (!FulfillmentRules.IsBeforeShipping(order.Status))
        {
            order.CancelRequestStatus = SellerOrder.CancelDeclined;
            order.CancelRespondedAt = now;
            repository.Notify(order.Order.BuyerUserId, "Yêu cầu hủy không thực hiện được",
                $"Đơn {order.SellerOrderCode} đã được giao cho đơn vị vận chuyển nên không thể hủy. "
                + "Bạn có thể khiếu nại sau khi nhận hàng.", order.SellerOrderId);
        }
    }

    private static void History(SellerOrder order, long actorId, string status, string reason, DateTime now) =>
        order.OrderStatusHistories.Add(new OrderStatusHistory
        {
            ChangedByUserId = actorId, OldStatus = order.Status, NewStatus = status,
            Reason = reason[..Math.Min(reason.Length, 500)], OccurredAt = now
        });
}
