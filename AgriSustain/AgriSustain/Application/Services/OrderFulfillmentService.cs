using System.Text.Json;
using AgriSustain.Application.Common;
using AgriSustain.Application.DTOs.Checkout;
using AgriSustain.Application.DTOs.Orders;
using AgriSustain.Application.Interfaces;
using AgriSustain.Domain.Entities;
using Microsoft.Extensions.Logging;

namespace AgriSustain.Application.Services;

public sealed partial class OrderFulfillmentService(
    IOrderRepository repository,
    IUnitOfWork unitOfWork,
    FulfillmentRules rules,
    TimeProvider clock,
    IFileStorageService storage,
    IShipmentBookingService shipmentBooking,
    INotificationGateway? notificationGateway = null,
    OrderRefundService? refundService = null,
    OrderNotificationService? notificationService = null,
    IOrderFeeService? fees = null
)
{
    public async Task<FeatureResult<PageResult<SellerOrderResponse>>> GetListAsync(
        long userId,
        SellerOrderQuery query,
        CancellationToken cancellationToken
    )
    {
        if (query.From > query.To)
        {
            return new(default, new FeatureError(
                "VALIDATION",
                FarmerOrderMessages.InvalidFilters,
                new Dictionary<string, string[]> { ["to"] = [FarmerOrderMessages.InvalidDates] }
            ));
        }

        if (
            query.Page is < 1 or > 100000
            || query.PageSize is < 1 or > 100
            || query.Keyword?.Length > 255
            || query.Status
                is not (
                    null
                    or ""
                    or "Pending"
                    or "Confirmed"
                    or "Preparing"
                    or "ReadyToShip"
                    or "Shipping"
                    or "Delivered"
                    or "Cancelled"
                    or "DeliveryFailed"
                    or "Returned"
                    or "Received"
                    or "Completed"
                )
            || query.OrderType is not (null or "" or "Retail" or "Wholesale" or "PreOrder")
            || query.PaymentStatus is not (null or "" or "Paid" or "AwaitingPayment")
        )
        {
            return FeatureResult<PageResult<SellerOrderResponse>>.Fail(
                "VALIDATION",
                FarmerOrderMessages.InvalidFilters
            );
        }

        return FeatureResult<PageResult<SellerOrderResponse>>.Ok(
            await repository.SearchOwnedAsync(userId, query, cancellationToken)
        );
    }

    public async Task<FeatureResult<SellerOrderResponse>> GetAsync(
        long userId,
        long id,
        CancellationToken cancellationToken
    )
    {
        var order = await repository.LoadOwnedContextAsync(userId, id, cancellationToken);
        return order is null
            ? Fail("NOT_FOUND", FarmerOrderMessages.ForbiddenOrder)
            : FeatureResult<SellerOrderResponse>.Ok(repository.Map(order));
    }

    public async Task<FeatureResult<SellerOrderResponse>> ActAsync(
        long userId,
        long id,
        string action,
        OrderActionRequest request,
        CancellationToken cancellationToken
    )
    {
        if (
            request is null
            || !Guid.TryParseExact(request.RequestKey, "D", out _)
            || request.Version?.Length != 64
            || request.Reason?.Length > (action == "reject" ? 500 : 100)
            || request.Explanation?.Length > 2000
            || request.EvidenceUrls?.Length > 5
        )
        {
            return Fail("VALIDATION", FarmerOrderMessages.InvalidAction);
        }

        if (action is "reject")
        {
            var trimmedReason = (request.Explanation ?? request.Reason)?.Trim();
            if (string.IsNullOrWhiteSpace(trimmedReason))
            {
                return InvalidRejectionReason(FarmerOrderMessages.ReasonRequired);
            }
            if (trimmedReason.Length > 500)
            {
                return InvalidRejectionReason(FarmerOrderMessages.ReasonTooLong);
            }
        }

        if (action == "delivery-report" && request.Reason is not ("DeliveryFailure" or "Return"))
        {
            return Fail("VALIDATION", FarmerOrderMessages.ReportTypeRequired);
        }

        if (
            action is "delivery-report" or "evidence"
            && (
                string.IsNullOrWhiteSpace(request.Explanation)
                || request.Explanation.Trim().Length < 15
                || request.EvidenceUrls is not { Length: > 0 }
            )
        )
        {
            return Fail("VALIDATION", FarmerOrderMessages.EvidenceRequired);
        }

        if (
            request.EvidenceUrls?.Any(url =>
                !IsOwnedEvidence(userId, url) || !storage.OwnsEvidence(userId, url)
            ) == true
        )
        {
            return Fail("VALIDATION", FarmerOrderMessages.EvidenceNotOwned);
        }

        await unitOfWork.BeginAsync(cancellationToken);
        if (!await repository.IsApprovedFarmerAsync(userId, cancellationToken))
        {
            return Fail("FORBIDDEN", FarmerOrderMessages.FarmerNotApproved);
        }

        var order = await repository.LoadOwnedContextAsync(userId, id, cancellationToken);
        if (order is null)
        {
            return Fail("NOT_FOUND", FarmerOrderMessages.ForbiddenOrder);
        }

        if (
            await repository.HasRequestAsync(request.RequestKey, cancellationToken)
            || FulfillmentRules.Version(order) != request.Version
        )
        {
            return Fail("CONFLICT", FarmerOrderMessages.Stale);
        }

        if (order.B2bcontractId.HasValue)
        {
            return Fail("CONFLICT", FarmerOrderMessages.ContractOrder);
        }

        decimal refundedAmount = 0;
        ShipmentBookingResult? booking = null;
        string previous = order.Status;
        var now = clock.GetUtcNow().UtcDateTime;

        string? validationError = ValidateAction(order, action, request.RequestKey);
        if (validationError is not null)
        {
            return Fail("CONFLICT", validationError);
        }

        if (action is "confirm" or "ready" or "dispatch" or "start-shipping")
        {
            var invalidQuantity = order.OrderItems.FirstOrDefault(item =>
                item.Quantity <= 0
                || item.OrderItemBatchAllocations.Any(allocation =>
                    allocation.AllocatedQuantity <= 0
                )
            );
            if (invalidQuantity is not null)
            {
                return Fail(
                    "VALIDATION",
                    $"Vui lòng kiểm tra số lượng sản phẩm {invalidQuantity.ProductNameSnapshot ?? invalidQuantity.Product.ProductName}: số lượng đặt và lượng phân bổ phải lớn hơn 0."
                );
            }

            var today = DateOnly.FromDateTime(clock.GetUtcNow().AddHours(7).DateTime);
            var blocked = order
                .OrderItems.SelectMany(item => item.OrderItemBatchAllocations)
                .FirstOrDefault(allocation =>
                    allocation.HarvestBatch.ExpirationDate is DateOnly expiry && expiry <= today
                    || allocation.HarvestBatch.Status is "Recalled" or "Blocked" or "Expired"
                );
            if (blocked is not null)
            {
                return Fail(
                    "CONFLICT",
                    $"Lô {blocked.HarvestBatch.BatchCode} đã hết hạn, bị thu hồi hoặc bị khóa. Không thể phân bổ hoặc xuất lô này."
                );
            }

            if (!rules.PaymentSatisfied(order) || !rules.AllocationsValid(order))
            {
                var items = string.Join(
                    ", ",
                    order.OrderItems.Select(item =>
                        item.ProductNameSnapshot ?? item.Product.ProductName
                    )
                );
                return Fail(
                    "CONFLICT",
                    action is "dispatch" or "start-shipping"
                        ? $"Không thể bắt đầu giao hàng. Vui lòng kiểm tra trạng thái đơn, thanh toán hoặc tiền cọc đã xác minh và phân bổ lô hàng hợp lệ cho: {items}."
                        : $"Đơn hàng chưa thể tiếp tục. Chưa đủ thanh toán hoặc tiền cọc đã xác minh, hoặc thiếu phân bổ lô hàng thực tế hợp lệ cho: {items}."
                );
            }
        }

        switch (action)
        {
            case "confirm":
                ApplyAction(order, action, request.RequestKey);
                break;
            case "ready":
                ApplyAction(order, action, request.RequestKey);
                break;
            case "dispatch"
            or "start-shipping":
                // The farm gets a real carrier waybill before the goods leave
                // stock. Without a waybill the order stays ready to ship and the farm sees the reason.
                booking = await shipmentBooking.BookAsync(BuildBookingRequest(order), cancellationToken);
                if (!booking.Succeeded)
                {
                    return Fail(booking.IsDataError ? "CONFLICT" : "UNAVAILABLE", booking.Error!);
                }
                Dispatch(order, userId, request.RequestKey, now, booking);
                ApplyAction(order, action, request.RequestKey);
                break;
            case "reject":
                var trimmedReason =
                    (request.Explanation ?? request.Reason)?.Trim()
                    ?? "Farmer rejected order before dispatch";
                decimal? pendingRefund = await CancelBeforeDispatchAsync(
                    order,
                    userId,
                    trimmedReason,
                    request.RequestKey,
                    now,
                    cancellationToken
                );
                if (pendingRefund is null)
                    return Fail("UNAVAILABLE", FarmerOrderMessages.RefundUnavailable);
                refundedAmount = pendingRefund.Value;
                break;
            case "delivery-report":
                ReportDelivery(order, userId, request, now);
                await repository.NotifySupportAsync(
                    id,
                    $"Đơn {order.SellerOrderCode} có báo cáo giao hàng thất bại hoặc hàng trả. Vui lòng xem hồ sơ và bằng chứng.",
                    cancellationToken
                );
                break;
            case "evidence":
                string? evidenceError = SubmitEvidence(order, userId, request, now);
                if (evidenceError is not null)
                {
                    return Fail("CONFLICT", evidenceError);
                }
                break;
            default:
                return Fail("VALIDATION", FarmerOrderMessages.UnsupportedAction);
        }

        if (action == "evidence")
        {
            await repository.NotifySupportAsync(
                id,
                $"Nông trại đã gửi giải trình và bằng chứng cho đơn {order.SellerOrderCode}. Vui lòng xem xét yêu cầu bổ sung bằng chứng.",
                cancellationToken
            );
        }

        // UC-RC-04: a customer cancel request is answered by what the farm does next.
        SettleCancelRequest(order, now);

        string historyReason = booking is not null
            ? $"Nông trại bắt đầu giao hàng qua {shipmentBooking.Provider} ({booking.CarrierName ?? "đơn vị vận chuyển"}), mã vận đơn {booking.TrackingNumber}"
            : request.Reason is null
            ? FulfillmentRules.HistoryReason(action)!
            : request.Reason
                + (
                    string.IsNullOrWhiteSpace(request.Explanation) ? "" : ": " + request.Explanation
                );
        if (order.Status != previous)
        {
            order.OrderStatusHistories.Add(
                new OrderStatusHistory
                {
                    ChangedByUserId = userId,
                    OldStatus = previous,
                    NewStatus = order.Status,
                    Reason = historyReason[..Math.Min(historyReason.Length, 500)],
                    OccurredAt = now,
                }
            );
        }

        FulfillmentRules.Aggregate(order.Order);
        repository.AddAudit(
            new AuditLog
            {
                PerformedByUserId = userId,
                EntityType = "SellerOrder",
                EntityId = id,
                Action = action,
                TraceId = request.RequestKey,
                OldValue = previous,
                NewValue = JsonSerializer.Serialize(booking is null
                    ? new { order.Status, request.Explanation }
                    : (object)new
                    {
                        order.Status,
                        request.Explanation,
                        Carrier = shipmentBooking.Provider,
                        booking.CarrierShipmentId,
                        booking.TrackingNumber,
                        booking.CarrierName,
                        booking.Fee,
                    }),
                OccurredAt = now,
            }
        );

        // Notifications & Transactional e-mails
        if (notificationService is not null)
        {
            string eventCode = action switch
            {
                "confirm" => "MSG185",
                "dispatch" or "start-shipping" => "MSG65",
                "reject" => "MSG186",
                _ => "UPDATE",
            };
            await notificationService.NotifyRetailCustomerAsync(
                order,
                eventCode,
                request.RequestKey,
                request.Explanation ?? request.Reason,
                action == "reject" ? refundedAmount : 0,
                cancellationToken
            );
        }
        else
        {
            string buyerMessage = action switch
            {
                "dispatch" or "start-shipping" =>
                    $"Đơn hàng {order.SellerOrderCode} đã được giao cho {booking!.CarrierName ?? "đơn vị vận chuyển"}, mã vận đơn {booking.TrackingNumber}. Bạn có thể theo dõi tiến độ tại Chi tiết đơn hàng.",
                "reject" => refundedAmount > 0
                    ? $"Đơn hàng {order.SellerOrderCode} đã bị từ chối bởi nông trại. Lý do: {request.Explanation ?? request.Reason}. Khoản hoàn {refundedAmount:N0} ₫ đang chờ bộ phận Tài chính chuyển khoản; bộ phận Tài chính sẽ xử lý về tài khoản đã lưu."
                    : $"Đơn hàng {order.SellerOrderCode} đã bị từ chối. Lý do: {request.Explanation ?? request.Reason}",
                "confirm" => $"Đơn hàng {order.SellerOrderCode} đã được xác nhận và đang chuẩn bị.",
                "ready" => $"Đơn hàng {order.SellerOrderCode} đã sẵn sàng giao.",
                "delivery-report" =>
                    $"Đã ghi nhận vấn đề giao hàng hoặc hàng trả cho đơn {order.SellerOrderCode}. Vụ việc đang chờ xem xét.",
                _ =>
                    $"Đã gửi giải trình và bằng chứng cho đơn hàng {order.SellerOrderCode} để xem xét.",
            };
            repository.Notify(
                order.Order.BuyerUserId,
                "Cập nhật đơn hàng",
                buyerMessage,
                order.SellerOrderId
            );
        }

        try
        {
            await repository.SaveFulfillmentAsync(order, unitOfWork, cancellationToken);
        }
        catch when (booking?.CarrierShipmentId is not null)
        {
            // The waybill exists at the carrier but the order was not saved: remove it so a retry does not book twice.
            await shipmentBooking.CancelAsync(booking.CarrierShipmentId, CancellationToken.None);
            throw;
        }
        return FeatureResult<SellerOrderResponse>.Ok(repository.Map(order));
    }

    /// <summary>
    /// Waybill data of the seller order: the farm (pickup address from its profile, owner's phone) sends one parcel
    /// to the recipient snapshot of the order; the subtotal is the declared value.
    /// </summary>
    private static ShipmentBookingRequest BuildBookingRequest(SellerOrder order)
    {
        var farm = order.FarmerProfile;
        var placed = order.Order;
        string? note = string.IsNullOrWhiteSpace(placed.OrderNotes) ? null : placed.OrderNotes.Trim();
        return new ShipmentBookingRequest(
            farm.FarmerProfileId,
            order.SellerOrderCode,
            new ShipmentParty(
                farm.FarmName,
                farm.User?.PhoneNumber ?? "",
                farm.Address,
                farm.PickupProvinceCode,
                farm.PickupDistrictCode,
                farm.PickupWardCode
            ),
            new ShipmentParty(
                placed.RecipientNameSnapshot,
                placed.RecipientPhoneSnapshot,
                string.IsNullOrWhiteSpace(placed.AddressDetailSnapshot)
                    ? placed.ShippingAddress
                    : placed.AddressDetailSnapshot,
                placed.ProvinceCodeSnapshot,
                placed.DistrictCodeSnapshot,
                placed.WardCodeSnapshot
            ),
            order.OrderItems.Select(item => new ShippingPackageLine(item.UnitSnapshot, item.Quantity)).ToList(),
            order.Subtotal,
            string.IsNullOrWhiteSpace(placed.DeliveryMethod) ? "Standard" : placed.DeliveryMethod,
            note is null ? null : note[..Math.Min(note.Length, 255)]
        );
    }

    /// <summary>
    /// FAR-06 AF1 steps shared by a farm rejection and the GBR-38 automatic cancellation: return the undispatched
    /// goods once, cancel the seller order, drop its platform fee (BR-FEE-08), create one pending Finance refund
    /// request for the paid share (never a bank transfer) and release voucher and point holds.
    /// </summary>
    /// <returns>The pending refund amount, or null when the order was paid but no refund service is available.</returns>
    private async Task<decimal?> CancelBeforeDispatchAsync(
        SellerOrder order,
        long actorUserId,
        string reason,
        string requestKey,
        DateTime now,
        CancellationToken cancellationToken
    )
    {
        decimal refundedAmount = 0;
        ReleaseUndispatchedGoods(order, now);
        order.Cancel(reason);
        // BR-FEE-08: the rejected seller order carries no platform fee.
        if (fees is not null)
        {
            await fees.ReverseCancelledAsync(order.SellerOrderId, cancellationToken);
        }
        if (refundService is not null)
        {
            // A pending Finance refund request; rejection never initiates a bank transfer.
            await refundService.RefundSellerShareOnceAsync(
                order,
                actorUserId,
                reason,
                requestKey,
                now,
                cancellationToken
            );
            refundedAmount = refundService.GetPendingAmount(order);
        }
        else if (rules.VerifiedPayment(order) > 0)
        {
            return null;
        }
        await repository.ReleasePurchaseHoldsAsync(order, cancellationToken);
        return refundedAmount;
    }

    /// <summary>Outcome of one GBR-38 check of a seller order.</summary>
    public enum ConfirmDeadlineOutcome
    {
        None,
        Reminded,
        Cancelled,
    }

    /// <summary>Request key (audit trace) of the GBR-38 automatic cancellation of a seller order.</summary>
    public static string ConfirmDeadlineKey(long sellerOrderId) => $"confirm-deadline:{sellerOrderId}";

    /// <summary>Reason recorded on the order, its history and the refund request when GBR-38 cancels it.</summary>
    public static string ConfirmDeadlineReason(int hours) =>
        $"Nông trại không xác nhận đơn trong {hours} giờ sau khi khách thanh toán";

    /// <summary>
    /// GBR-38: checks one paid retail seller order that is still waiting for the farm. Inside the reminder window
    /// the farm gets one in-system and e-mail reminder. Once the deadline has passed the system cancels the order
    /// with the same steps as a farm rejection (FAR-06 AF1): goods returned, no platform fee, one pending Finance
    /// refund request for the paid share, holds released, the RetailCustomer notified (MSG186) and the farm told
    /// why. A confirmed, rejected or cancelled order, or one checked again, is left unchanged.
    /// </summary>
    public async Task<ConfirmDeadlineOutcome> EnforceConfirmDeadlineAsync(
        long sellerOrderId,
        CancellationToken cancellationToken
    )
    {
        await unitOfWork.BeginAsync(cancellationToken);
        var order = await repository.LoadForSystemAsync(sellerOrderId, cancellationToken);
        DateTime now = clock.GetUtcNow().UtcDateTime;
        if (order is null || rules.ConfirmDeadline(order) is not { } deadline)
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            return ConfirmDeadlineOutcome.None;
        }

        long farmerUserId = order.FarmerProfile.UserId;
        if (now < deadline)
        {
            string reminderKey = ConfirmDeadlineKey(sellerOrderId) + ":reminder";
            if (
                rules.FarmerConfirmReminderHours == 0
                || now < deadline.AddHours(-rules.FarmerConfirmReminderHours)
                || await repository.NotificationKeyExistsAsync(
                    reminderKey + ":InApp",
                    cancellationToken
                )
            )
            {
                await unitOfWork.RollbackAsync(cancellationToken);
                return ConfirmDeadlineOutcome.None;
            }

            string due = deadline.AddHours(7).ToString("HH:mm dd/MM/yyyy", System.Globalization.CultureInfo.InvariantCulture);
            string content =
                $"Đơn hàng {order.SellerOrderCode} đã được khách thanh toán và đang chờ bạn xác nhận. "
                + $"Vui lòng xác nhận hoặc từ chối trước {due}. Quá hạn, hệ thống sẽ tự hủy đơn và hoàn tiền cho khách.";
            QueueFarmerNotice(order, reminderKey, "Sắp hết hạn xác nhận đơn hàng", content, now);
            await repository.SaveFulfillmentAsync(order, unitOfWork, cancellationToken);
            return ConfirmDeadlineOutcome.Reminded;
        }

        string requestKey = ConfirmDeadlineKey(sellerOrderId);
        if (await repository.HasRequestAsync(requestKey, cancellationToken))
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            return ConfirmDeadlineOutcome.None;
        }

        int hours = rules.FarmerConfirmHours;
        string reason = ConfirmDeadlineReason(hours);
        string previous = order.Status;
        // The refund request records the farm owner as its creator until Finance processes it.
        decimal? refundedAmount = await CancelBeforeDispatchAsync(
            order,
            farmerUserId,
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
        repository.AddAudit(
            new AuditLog
            {
                PerformedByUserId = null,
                EntityType = "SellerOrder",
                EntityId = sellerOrderId,
                Action = "confirm-deadline-cancel",
                TraceId = requestKey,
                OldValue = previous,
                NewValue = JsonSerializer.Serialize(new { order.Status, Reason = reason }),
                OccurredAt = now,
            }
        );

        if (notificationService is not null)
        {
            await notificationService.NotifyRetailCustomerAsync(
                order,
                "MSG186",
                requestKey,
                reason,
                refundedAmount.Value,
                cancellationToken
            );
        }
        else
        {
            repository.Notify(
                order.Order.BuyerUserId,
                "Đơn hàng đã hủy",
                $"Đơn hàng {order.SellerOrderCode} đã bị hủy. Lý do: {reason}.",
                sellerOrderId
            );
        }

        QueueFarmerNotice(
            order,
            requestKey + ":farmer",
            "Đơn hàng đã tự hủy do quá hạn xác nhận",
            $"Đơn hàng {order.SellerOrderCode} đã bị hệ thống tự hủy vì không được xác nhận trong {hours} giờ "
                + "sau khi khách thanh toán. Hàng giữ cho đơn đã được trả về lô và khách sẽ được hoàn tiền.",
            now
        );
        await repository.SaveFulfillmentAsync(order, unitOfWork, cancellationToken);
        return ConfirmDeadlineOutcome.Cancelled;
    }

    /// <summary>One in-system notice (sent) and one e-mail (queued) to the farm owner, keyed so each is sent once.</summary>
    private void QueueFarmerNotice(
        SellerOrder order,
        string key,
        string title,
        string content,
        DateTime now
    ) => QueueNotice(order, order.FarmerProfile.UserId, "FarmerOrderUpdate", key, title, content, now);

    /// <summary>One in-system notice (sent) and one e-mail (queued) to the retail customer, keyed so each is sent once.</summary>
    private void QueueCustomerNotice(
        SellerOrder order,
        string key,
        string title,
        string content,
        DateTime now
    ) => QueueNotice(order, order.Order.BuyerUserId, "Order", key, title, content, now);

    private void QueueNotice(
        SellerOrder order,
        long userId,
        string notificationType,
        string key,
        string title,
        string content,
        DateTime now
    )
    {
        foreach (var channel in new[] { "InApp", "Email" })
        {
            repository.SaveNotificationsAsync(
                new Notification
                {
                    UserId = userId,
                    Title = channel == "Email" ? $"[AgriSustain] {title}" : title,
                    Content = content,
                    NotificationType = notificationType,
                    DeliveryChannel = channel,
                    DeliveryStatus = channel == "InApp" ? "Sent" : "Pending",
                    SentAt = now,
                    RelatedRecordType = "SellerOrder",
                    RelatedRecordId = order.SellerOrderId,
                    PayloadJson = $"{key}:{channel}",
                }
            );
        }
    }

    public string? ValidateAction(SellerOrder order, string action, string requestKey)
    {
        return action switch
        {
            "confirm" when order.Status != "Pending" => FarmerOrderMessages.InvalidStatus,
            "ready" when !FulfillmentRules.IsConfirmed(order.Status) =>
                FarmerOrderMessages.NotConfirmed,
            "dispatch" or "start-shipping" when !FulfillmentRules.IsReady(order.Status) =>
                FarmerOrderMessages.NotReady,
            "reject" when !FulfillmentRules.IsBeforeShipping(order.Status) =>
                FarmerOrderMessages.AlreadyDispatched,
            "delivery-report"
                when !FulfillmentRules.IsShipping(order.Status)
                    && order.Status is not ("Delivered" or "DeliveryFailed") =>
                FarmerOrderMessages.ReportClosed,
            _ => null,
        };
    }

    public void ApplyAction(SellerOrder order, string action, string requestKey)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        switch (action)
        {
            case "confirm":
                order.Confirm();
                break;
            case "ready":
                order.MarkReadyToShip();
                break;
            case "dispatch"
            or "start-shipping":
                order.MarkShipping();
                break;
            case "reject":
                throw new InvalidOperationException(
                    "Use the validated rejection flow with a reason."
                );
        }
    }

    public void ReleaseUndispatchedGoods(SellerOrder order, DateTime now)
    {
        foreach (
            var allocation in order
                .OrderItems.SelectMany(x => x.OrderItemBatchAllocations)
                .Where(x => x.AllocationStatus == "Reserved")
        )
        {
            allocation.HarvestBatch.ReleaseReservation(allocation.AllocatedQuantity);
            allocation.AllocationStatus = "Released";
            allocation.ReleasedAt = now;
        }
    }

    public PackingSlipResponse BuildPackingSlip(SellerOrder order)
    {
        var items = order
            .OrderItems.Select(item => new PackingSlipItemResponse(
                item.ProductNameSnapshot ?? item.Product.ProductName,
                item.UnitSnapshot,
                item.Quantity,
                item.UnitPriceSnapshot,
                item.SubTotal,
                item.OrderItemBatchAllocations.FirstOrDefault()?.HarvestBatch?.BatchCode,
                item.OrderItemBatchAllocations.FirstOrDefault()?.HarvestBatch?.ExpirationDate
            ))
            .ToList();

        return new PackingSlipResponse(
            order.SellerOrderId,
            order.SellerOrderCode,
            order.Order.OrderCode,
            order.Order.RecipientNameSnapshot,
            FulfillmentRules.MaskPhone(order.Order.RecipientPhoneSnapshot),
            order.Order.ShippingAddress,
            order.Order.OrderDate,
            order.Order.OrderNotes,
            items,
            order.Subtotal,
            order.DeliveryFee,
            order.Order.VoucherCodeSnapshot,
            order.DiscountShare,
            order.FinalAmount
        );
    }

    private void Dispatch(
        SellerOrder order,
        long userId,
        string requestKey,
        DateTime now,
        ShipmentBookingResult booking
    )
    {
        var shipment = new Shipment
        {
            ShipmentStatus = "InTransit",
            ShippedAt = now,
            TrackingNumber = booking.TrackingNumber,
        };
        foreach (var allocation in order.OrderItems.SelectMany(x => x.OrderItemBatchAllocations))
        {
            allocation.HarvestBatch.ConsumeReservation(allocation.AllocatedQuantity);
            allocation.AllocationStatus = "Consumed";
            repository.AddMovement(
                new InventoryMovement
                {
                    HarvestBatchId = allocation.HarvestBatchId,
                    OrderItemBatchAllocationId = allocation.OrderItemBatchAllocationId,
                    RecordedByUserId = userId,
                    MovementType = "StockOut",
                    QuantityChange = -allocation.AllocatedQuantity,
                    Reason = $"{shipmentBooking.Provider} dispatch {booking.TrackingNumber}",
                    OccurredAt = now,
                    RequestKey = requestKey + ":" + allocation.OrderItemBatchAllocationId,
                }
            );
            shipment.ShipmentItems.Add(
                new ShipmentItem
                {
                    OrderItemBatchAllocationId = allocation.OrderItemBatchAllocationId,
                    ShippedQuantity = allocation.AllocatedQuantity,
                    ReconciliationStatus = "Pending",
                }
            );
        }

        order.Shipments.Add(shipment);
    }

    private void ReportDelivery(
        SellerOrder order,
        long userId,
        OrderActionRequest request,
        DateTime now
    )
    {
        foreach (
            var shipment in order.Shipments.Where(x =>
                x.ShipmentStatus is "InTransit" or "Shipping" or "Delivered"
            )
        )
        {
            shipment.ShipmentStatus = request.Reason == "Return" ? "Returned" : "Failed";
        }

        order.Status = request.Reason == "Return" ? "Returned" : "DeliveryFailed";
        var ticket = new DisputeTicket
        {
            SubmittedByUserId = userId,
            DisputeReason = "DeliveryIssue",
            Description = request.Explanation,
            TicketStatus = "Open",
            CreatedAt = now,
        };
        foreach (var url in request.EvidenceUrls ?? [])
        {
            ticket.DisputeEvidences.Add(
                new DisputeEvidence
                {
                    SubmittedByUserId = userId,
                    FileUrl = url,
                    Description = request.Explanation,
                    SubmittedAt = now,
                }
            );
        }

        order.DisputeTickets.Add(ticket);
    }

    private string? SubmitEvidence(
        SellerOrder order,
        long userId,
        OrderActionRequest request,
        DateTime now
    )
    {
        var match = order.DisputeTickets
            .SelectMany(ticket => ticket.DisputeEvidenceRequests,
                (ticket, evidenceRequest) => new { Ticket = ticket, Request = evidenceRequest })
            .SingleOrDefault(item =>
                item.Request.EvidenceRequestId == request.EvidenceRequestId
                && item.Request.RequestedPartyUserId == userId);
        if (match is null || !match.Ticket.IsAwaitingDecision || !match.Request.IsOpenFor(userId))
        {
            return "Yêu cầu bằng chứng không hợp lệ hoặc đã trả lời.";
        }

        var evidenceRequest = match.Request;
        if (now > evidenceRequest.ResponseDeadline)
        {
            return "Đã hết hạn 48 giờ phản hồi yêu cầu bổ sung bằng chứng. Vui lòng liên hệ nhân viên hỗ trợ được phân công; phản hồi quá hạn chưa được tiếp nhận.";
        }

        foreach (string url in request.EvidenceUrls ?? [])
        {
            repository.AddEvidence(
                new DisputeEvidence
                {
                    DisputeTicketId = evidenceRequest.DisputeTicketId,
                    EvidenceRequestId = evidenceRequest.EvidenceRequestId,
                    SubmittedByUserId = userId,
                    FileUrl = url,
                    Description = request.Explanation,
                    SubmittedAt = now,
                }
            );
        }

        evidenceRequest.MarkAnswered(now);
        match.Ticket.MarkUnderReviewWhenAnswered();
        return null;
    }

    private static bool IsOwnedEvidence(long userId, string? url) =>
        url is not null
        && url.StartsWith($"/api/files/evidence/{userId}/", StringComparison.Ordinal)
        && !url.Contains("..")
        && url.Length < 500;

    private static FeatureResult<SellerOrderResponse> InvalidRejectionReason(string message) =>
        new(default, new FeatureError("VALIDATION", message,
            new Dictionary<string, string[]> { ["explanation"] = [message] }));

    private static FeatureResult<SellerOrderResponse> Fail(string code, string message) =>
        FeatureResult<SellerOrderResponse>.Fail(code, message);
}
