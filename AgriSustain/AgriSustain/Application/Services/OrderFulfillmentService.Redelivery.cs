using System.Text.Json;
using AgriSustain.Application.Common;
using AgriSustain.Application.DTOs.Orders;
using AgriSustain.Domain.Entities;

namespace AgriSustain.Application.Services;

/// <summary>
/// Customer Support follows up a failed delivery: corrects the recipient after calling the customer and asks the carrier
/// to deliver again. The order status is not set here: it changes when the carrier reports the parcel moving.
/// </summary>
public sealed partial class OrderFulfillmentService
{
    public async Task<FeatureResult<PageResult<FailedDeliveryRow>>> GetFailedDeliveriesAsync(FailedDeliveryQuery query,
        CancellationToken cancellationToken) =>
        query.Page is < 1 or > 100000 || query.PageSize is < 1 or > 100 || query.Keyword?.Length > 100
            ? FeatureResult<PageResult<FailedDeliveryRow>>.Fail("VALIDATION", FarmerOrderMessages.InvalidFilters)
            : FeatureResult<PageResult<FailedDeliveryRow>>.Ok(await repository.SearchFailedDeliveriesAsync(
                query.Keyword?.Trim(), query.Page, query.PageSize, cancellationToken));

    public async Task<FeatureResult<FailedDeliveryDetail>> GetFailedDeliveryAsync(long sellerOrderId,
        CancellationToken cancellationToken)
    {
        var order = await repository.LoadForSystemAsync(sellerOrderId, cancellationToken);
        if (order is null || !IsFailedDelivery(order))
        {
            return FeatureResult<FailedDeliveryDetail>.Fail("NOT_FOUND", NoFailedDelivery);
        }
        var placed = order.Order;
        var recipient = CurrentRecipient(placed);
        return FeatureResult<FailedDeliveryDetail>.Ok(new(order.SellerOrderId, order.SellerOrderCode, placed.OrderCode,
            order.Status, order.FarmerProfile.FarmName, order.FarmerProfile.User?.PhoneNumber,
            Waybill(order)?.TrackingNumber, recipient.Name, recipient.Phone, recipient.Detail,
            string.Join(", ", new[] { placed.WardNameSnapshot, placed.DistrictNameSnapshot, placed.ProvinceNameSnapshot }
                .Where(x => !string.IsNullOrWhiteSpace(x))),
            RedeliveryBlock(order), RecipientRules.NothingDelivered(placed), order.OrderStatusHistories.Count,
            order.OrderStatusHistories.OrderBy(x => x.OccurredAt)
                .Select(x => new DeliveryHistoryItem(x.OccurredAt,
                    string.IsNullOrWhiteSpace(x.Reason) ? x.NewStatus : FulfillmentRules.HistoryReason(x.Reason) ?? x.Reason))
                .ToList()));
    }

    public async Task<FeatureResult<RedeliveryResult>> RequestRedeliveryAsync(long supportUserId, long sellerOrderId,
        RedeliveryRequest request, CancellationToken cancellationToken)
    {
        if (request is null || !Guid.TryParseExact(request.RequestKey, "D", out _))
        {
            return FeatureResult<RedeliveryResult>.Fail("VALIDATION", FarmerOrderMessages.InvalidAction);
        }
        var changed = new Recipient(request.RecipientName?.Trim() ?? "", request.Phone?.Trim() ?? "",
            request.Detail?.Trim() ?? "");
        string note = request.Note?.Trim() ?? "";
        var errors = new Dictionary<string, string[]>();
        if (note.Length is < 3 or > 300)
        {
            errors["note"] = ["Vui lòng ghi nội dung đã xác nhận với khách (3–300 ký tự)."];
        }

        await unitOfWork.BeginAsync(cancellationToken);
        var found = await repository.LoadForSystemAsync(sellerOrderId, cancellationToken);
        if (found is null || !IsFailedDelivery(found))
        {
            return FeatureResult<RedeliveryResult>.Fail("NOT_FOUND", NoFailedDelivery);
        }
        // All farm parts share the recipient, so their parcels are corrected together.
        var parts = await repository.LoadBuyerPartsAsync(found.Order.BuyerUserId, sellerOrderId, cancellationToken);
        var order = parts.First(x => x.SellerOrderId == sellerOrderId);
        var placed = order.Order;
        var old = CurrentRecipient(placed);
        bool recipientChanged = changed != old;
        if (recipientChanged)
        {
            foreach (var (field, messages) in RecipientErrors(changed.Name, changed.Phone, changed.Detail))
            {
                errors[field] = messages;
            }
        }
        if (errors.Count > 0)
        {
            return new(default, new FeatureError("VALIDATION", errors.Values.First()[0], errors));
        }
        if (await repository.HasRequestAsync(request.RequestKey!, cancellationToken)
            || request.Version != order.OrderStatusHistories.Count)
        {
            return FeatureResult<RedeliveryResult>.Fail("CONFLICT", FarmerOrderMessages.Stale);
        }
        if (RedeliveryBlock(order) is { } blocked)
        {
            return FeatureResult<RedeliveryResult>.Fail("CONFLICT", blocked);
        }
        if (recipientChanged && !RecipientRules.NothingDelivered(placed))
        {
            return FeatureResult<RedeliveryResult>.Fail("CONFLICT",
                "Một kiện khác của đơn đã giao đến địa chỉ này nên không sửa được người nhận. Bạn vẫn có thể yêu cầu giao lại với thông tin cũ.");
        }

        List<string> corrected = [];
        if (recipientChanged)
        {
            (var error, corrected) = await SendRecipientAsync(parts, old, changed, cancellationToken);
            if (error is not null)
            {
                return new(default, error);
            }
        }

        string waybill = Waybill(order)!.TrackingNumber!;
        bool requested;
        string? problem;
        try
        {
            var redelivery = await shipmentBooking.RedeliverAsync(waybill, cancellationToken);
            (requested, problem) = (redelivery.Succeeded, redelivery.Error);
            if (!requested && !recipientChanged)
            {
                return FeatureResult<RedeliveryResult>.Fail(redelivery.IsRefused ? "CONFLICT" : "UNAVAILABLE", problem!);
            }

            var now = clock.GetUtcNow().UtcDateTime;
            if (recipientChanged)
            {
                WriteRecipient(placed, parts, old, changed, supportUserId, "Hỗ trợ", now);
            }
            if (requested)
            {
                History(order, supportUserId, order.Status, $"Hỗ trợ yêu cầu giao lại vận đơn {waybill}", now);
                repository.Notify(order.FarmerProfile.UserId, "Đã yêu cầu giao lại",
                    $"Đơn {order.SellerOrderCode} giao chưa thành công. Hỗ trợ đã yêu cầu đơn vị vận chuyển giao lại; bạn không cần làm gì thêm.",
                    sellerOrderId);
            }
            repository.Notify(placed.BuyerUserId, requested ? "Đơn hàng sẽ được giao lại" : "Đã sửa thông tin nhận hàng",
                $"Đơn {order.SellerOrderCode}: "
                + (requested ? "hỗ trợ đã yêu cầu đơn vị vận chuyển giao lại" : "hỗ trợ đã sửa thông tin nhận hàng")
                + $" đến {changed.Name}, {changed.Phone}, {placed.ShippingAddress}. Nếu chưa đúng, vui lòng liên hệ hỗ trợ ngay.",
                sellerOrderId);
            repository.AddAudit(new AuditLog
            {
                PerformedByUserId = supportUserId, EntityType = "SellerOrder", EntityId = sellerOrderId,
                Action = "SupportRedelivery", TraceId = request.RequestKey, OccurredAt = now,
                OldValue = JsonSerializer.Serialize(old),
                NewValue = JsonSerializer.Serialize(new
                {
                    changed.Name, changed.Phone, changed.Detail, Waybill = waybill, Requested = requested, Note = note
                })
            });
            await repository.SaveFulfillmentAsync(order, unitOfWork, cancellationToken);
        }
        catch
        {
            await RestoreRecipientAsync(corrected, old);
            throw;
        }

        return FeatureResult<RedeliveryResult>.Ok(requested
            ? new(true, recipientChanged
                ? "Đã sửa thông tin nhận hàng và gửi yêu cầu giao lại."
                : "Đã gửi yêu cầu giao lại.")
            : new(false, $"Đã sửa thông tin nhận hàng, nhưng chưa yêu cầu giao lại được. {problem}"));
    }

    private const string NoFailedDelivery = "Không tìm thấy đơn giao thất bại đang chờ xử lý.";

    /// <summary>Still with the carrier after at least one failed attempt.</summary>
    internal static bool IsFailedDelivery(SellerOrder order) => order.B2bcontractId is null
        && RecipientRules.IsWithCarrier(order.Status)
        && order.OrderStatusHistories.Any(x => x.NewStatus == "DeliveryFailed");

    private static string? RedeliveryBlock(SellerOrder order) =>
        order.DisputeTickets.Any(x => x.IsAwaitingDecision || x.TicketStatus == "Reviewing")
            ? "Đơn đang có khiếu nại chưa xử lý. Vui lòng giải quyết trong mục Xử lý khiếu nại trước."
        : Waybill(order) is not { } shipment ? "Đơn không có mã vận đơn nên không thể yêu cầu giao lại."
        : shipment.ShipmentStatus is not ("InTransit" or "Shipping" or "Failed")
            ? "Vận đơn đã kết thúc nên không thể giao lại."
        : null;
}
