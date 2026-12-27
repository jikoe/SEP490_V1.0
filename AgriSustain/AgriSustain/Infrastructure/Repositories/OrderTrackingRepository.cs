using AgriSustain.Application.Common;
using AgriSustain.Application.DTOs.Orders;
using AgriSustain.Application.Interfaces.Repositories;
using AgriSustain.Domain.Entities;
using AgriSustain.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace AgriSustain.Infrastructure.Repositories;

public sealed class OrderTrackingRepository(AgriSustainContext db, TimeProvider clock,
    AgriSustain.Application.Services.FulfillmentRules? rules = null,
    AgriSustain.Application.Services.Complaints.ReturnPolicyRules? returnPolicy = null)
    : IOrderTrackingRepository
{
    /// <summary>Return policy: hours after delivery during which a complaint may be sent.</summary>
    private int ReturnWindowHours =>
        returnPolicy?.RequestWindowHours ?? OrderFeedbackRules.DefaultRequestWindowHours;

    private static readonly string[] s_settledPaymentStatuses =
        ["Success", "Succeeded", "Paid", "Completed"];

    public async Task<PagedResponse<OrderSummaryDto>> GetOrdersByBuyerAsync(
        long buyerId, OrderQuery query, CancellationToken cancellationToken)
    {
        var ordersQuery = db.Orders
            .AsNoTracking()
            .Where(o => o.BuyerUserId == buyerId);

        if (!string.IsNullOrWhiteSpace(query.Status) && query.Status != "All")
        {
            ordersQuery = ordersQuery.Where(o => o.OrderStatus == query.Status);
        }

        if (!string.IsNullOrWhiteSpace(query.Keyword))
        {
            // Order codes are displayed as "#RC-..." / "#ORD-..." so a pasted "#" is ignored.
            string kw = query.Keyword.Trim().TrimStart('#').Trim();
            ordersQuery = ordersQuery.Where(o =>
                o.OrderCode.Contains(kw)
                || o.SellerOrders.Any(so => so.OrderItems
                    .Any(oi => (oi.ProductNameSnapshot ?? "").Contains(kw))));
        }

        int totalCount = await ordersQuery.CountAsync(cancellationToken);

        var orders = await WithTrackingData(ordersQuery
                .OrderByDescending(o => o.OrderDate)
                .Skip((query.Page - 1) * query.PageSize)
                .Take(query.PageSize))
            .ToListAsync(cancellationToken);

        var complaints = await GetComplaintFlagsAsync(
            buyerId, orders.Select(order => order.OrderId).ToArray(), cancellationToken);
        var now = clock.GetUtcNow().UtcDateTime;
        var dtoList = orders.Select(o => new OrderSummaryDto(
            OrderId: o.OrderId,
            OrderCode: o.OrderCode,
            OrderDate: Utc(o.OrderDate),
            OrderStatus: o.OrderStatus,
            PaymentMethod: o.PaymentMethod,
            DeliveryMethod: o.DeliveryMethod,
            TotalAmount: o.TotalAmount,
            DeliveryFee: o.DeliveryFee,
            DiscountAmount: o.DiscountAmount,
            FinalAmount: o.FinalAmount,
            RecipientName: o.RecipientNameSnapshot,
            RecipientPhone: o.RecipientPhoneSnapshot,
            ShippingAddress: o.ShippingAddress,
            TrackingNumber: TrackingNumber(o),
            SellerOrders: SellerOrders(o),
            HasComplaints: complaints.ContainsKey(o.OrderId),
            ComplaintNeedsResponse: complaints.GetValueOrDefault(o.OrderId),
            CanSubmitComplaint: OrderFeedbackRules.HasComplaintEligibleItems(o, now, ReturnWindowHours),
            CanRefuseDelivery: OrderFeedbackRules.HasRefusableItems(o))).ToList();

        return new PagedResponse<OrderSummaryDto>(
            dtoList,
            totalCount,
            query.Page,
            query.PageSize);
    }

    public async Task<OrderDetailDto?> GetOrderDetailAsync(
        long buyerId, long orderId, CancellationToken cancellationToken)
    {
        var o = await WithTrackingData(db.Orders.AsNoTracking())
            .Include(o => o.PaymentTransactions)
            .FirstOrDefaultAsync(
                o => o.OrderId == orderId && o.BuyerUserId == buyerId,
                cancellationToken);

        if (o == null)
        {
            return null;
        }

        var timeline = new List<OrderStatusTimelineDto>
        {
            new("Created", Utc(o.OrderDate), "Khách hàng tạo đơn")
        };
        timeline.AddRange(o.SellerOrders
            .SelectMany(so => so.OrderStatusHistories.Select(history =>
                new OrderStatusTimelineDto(
                    history.NewStatus,
                    Utc(history.OccurredAt),
                    $"{so.SellerNameSnapshot ?? so.FarmerProfile.FarmName}: "
                        + (string.IsNullOrWhiteSpace(history.Reason)
                            ? history.NewStatus : AgriSustain.Application.Services.FulfillmentRules.HistoryReason(history.Reason)))))
            .OrderBy(entry => entry.Timestamp));

        bool isPaid = o.PaymentTransactions
            .Any(p => s_settledPaymentStatuses.Contains(p.PaymentStatus));

        DateTime? deliveredAt = o.SellerOrders.Select(seller => seller.DeliveredAt).Max()
            ?? o.SellerOrders
            .SelectMany(so => so.OrderStatusHistories)
            .Where(history => history.NewStatus == "Delivered")
            .Select(history => (DateTime?)history.OccurredAt)
            .Max();

        var complaints = await GetComplaintFlagsAsync(buyerId, [orderId], cancellationToken);
        string transferPrefix = AgriSustain.Application.Services.Refunds.TransferErrorRefunds.RequestKeyPrefix;
        var transferRefunds = (await db.RefundTransactions.AsNoTracking()
            .Where(r => r.PaymentTransaction.OrderId == orderId && r.RequestKey.StartsWith(transferPrefix))
            .OrderBy(r => r.RefundTransactionId)
            .Select(r => new
            {
                r.RefundCode, r.Amount, r.RefundStatus, r.Reason,
                ReceivedAt = r.PaymentTransaction.PaidAt ?? r.PaymentTransaction.RequestedAt,
                NeedsAccount = r.ReceiverAccountNumber == null
            })
            .ToListAsync(cancellationToken))
            .Select(r => new TransferRefundNoticeDto(r.RefundCode, r.Amount, r.RefundStatus, r.Reason,
                Utc(r.ReceivedAt), r.NeedsAccount))
            .ToList();
        return new OrderDetailDto(
            OrderId: o.OrderId,
            OrderCode: o.OrderCode,
            OrderDate: Utc(o.OrderDate),
            OrderStatus: o.OrderStatus,
            PaymentMethod: o.PaymentMethod,
            DeliveryMethod: o.DeliveryMethod,
            TotalAmount: o.TotalAmount,
            DeliveryFee: o.DeliveryFee,
            DiscountAmount: o.DiscountAmount,
            FinalAmount: o.FinalAmount,
            RecipientName: o.RecipientNameSnapshot,
            RecipientPhone: o.RecipientPhoneSnapshot,
            ShippingAddress: o.ShippingAddress,
            TrackingNumber: TrackingNumber(o),
            PaymentStatus: isPaid ? "Paid" : "Unpaid",
            ExpectedDeliveryDate: o.ExpectedDeliveryDate.HasValue
                ? Utc(o.ExpectedDeliveryDate.Value) : null,
            SellerOrders: SellerOrders(o),
            Timeline: timeline,
            DeliveredAt: deliveredAt.HasValue ? Utc(deliveredAt.Value) : null,
            ReservationExpiresAt: o.ReservationExpiresAt.HasValue
                ? Utc(o.ReservationExpiresAt.Value) : null,
            HasComplaints: complaints.ContainsKey(orderId),
            ComplaintNeedsResponse: complaints.GetValueOrDefault(orderId),
            CanSubmitComplaint: OrderFeedbackRules.HasComplaintEligibleItems(
                o, clock.GetUtcNow().UtcDateTime, ReturnWindowHours),
            CanRefuseDelivery: OrderFeedbackRules.HasRefusableItems(o),
            TransferRefunds: transferRefunds,
            AddressDetail: o.AddressDetailSnapshot ?? o.ShippingAddress,
            AddressArea: string.Join(", ", new[] { o.WardNameSnapshot, o.DistrictNameSnapshot, o.ProvinceNameSnapshot }
                .Where(name => !string.IsNullOrWhiteSpace(name))),
            CanEditRecipient: RecipientRules.CanEdit(o));
    }

    private Task<Dictionary<long, bool>> GetComplaintFlagsAsync(
        long buyerId, long[] orderIds, CancellationToken ct)
    {
        if (orderIds.Length == 0)
        {
            return Task.FromResult(new Dictionary<long, bool>());
        }
        var now = clock.GetUtcNow().UtcDateTime;
        return db.Orders.AsNoTracking()
            .Where(order => orderIds.Contains(order.OrderId) && order.BuyerUserId == buyerId
                && order.OrderType == "Retail"
                && order.SellerOrders.Any(seller => seller.DisputeTickets.Any()))
            .Select(order => new
            {
                order.OrderId,
                NeedsResponse = order.SellerOrders.Any(seller => seller.DisputeTickets.Any(ticket =>
                    (ticket.TicketStatus == DisputeTicket.StatusOpen
                        || ticket.TicketStatus == DisputeTicket.StatusUnderReview
                        || ticket.TicketStatus == DisputeTicket.StatusWaitingInfo)
                    && ticket.DisputeEvidenceRequests.Any(request =>
                        request.RequestedPartyUserId == buyerId
                        && request.RequestStatus == DisputeTicket.EvidenceRequestPending
                        && request.RespondedAt == null
                        && (request.DueAt ?? request.RequestedAt.AddHours(48)) >= now)))
            }).ToDictionaryAsync(order => order.OrderId, order => order.NeedsResponse, ct);
    }

    public async Task<OrderDetailDto?> GetOrderDetailByCodeAsync(
        long buyerId, string orderCode, CancellationToken cancellationToken)
    {
        var o = await db.Orders
            .AsNoTracking()
            .FirstOrDefaultAsync(
                o => o.OrderCode == orderCode && o.BuyerUserId == buyerId,
                cancellationToken);

        if (o == null)
        {
            return null;
        }

        return await GetOrderDetailAsync(buyerId, o.OrderId, cancellationToken);
    }

    public async Task MarkOrderNotificationsReadAsync(
        long buyerId, long orderId, CancellationToken cancellationToken) =>
        await db.Notifications
            .Where(n => n.UserId == buyerId && !n.IsRead
                && n.RelatedRecordType == "Order" && n.RelatedRecordId == orderId)
            .ExecuteUpdateAsync(set => set.SetProperty(n => n.IsRead, true), cancellationToken);

    public Task<Order?> GetOrderForReceiptAsync(
        long buyerId, long orderId, CancellationToken cancellationToken) =>
        db.Orders
            .Include(o => o.SellerOrders).ThenInclude(so => so.DisputeTickets)
            .Include(o => o.SellerOrders).ThenInclude(so => so.Shipments)
            .FirstOrDefaultAsync(o => o.OrderId == orderId && o.BuyerUserId == buyerId, cancellationToken);

    private static IQueryable<Order> WithTrackingData(IQueryable<Order> orders) => orders
        .Include(o => o.SellerOrders)
            .ThenInclude(so => so.FarmerProfile)
        .Include(o => o.SellerOrders)
            .ThenInclude(so => so.OrderStatusHistories)
        .Include(o => o.SellerOrders)
            .ThenInclude(so => so.DisputeTickets)
        .Include(o => o.SellerOrders)
            .ThenInclude(so => so.Shipments)
        .Include(o => o.SellerOrders)
            .ThenInclude(so => so.OrderItems)
                .ThenInclude(oi => oi.ProductReview)
        .Include(o => o.SellerOrders)
            .ThenInclude(so => so.OrderItems)
                .ThenInclude(oi => oi.Product)
                    .ThenInclude(p => p.ProductImages)
        .Include(o => o.SellerOrders)
            .ThenInclude(so => so.OrderItems)
                .ThenInclude(oi => oi.OrderItemBatchAllocations)
                    .ThenInclude(a => a.HarvestBatch)
                        .ThenInclude(b => b.CropSeason)
        .Include(o => o.SellerOrders)
            .ThenInclude(so => so.OrderItems)
                .ThenInclude(oi => oi.OrderItemBatchAllocations)
                    .ThenInclude(a => a.HarvestBatch)
                        .ThenInclude(b => b.TraceabilityQrcode)
        .AsSplitQuery();

    /// <summary>
    /// GBR-38: when the farm must confirm or reject its paid part of the order. Only known where the payments are
    /// loaded (order detail).
    /// </summary>
    private DateTimeOffset? ConfirmDeadline(SellerOrder so) =>
        rules is not null && AgriSustain.Application.Services.FulfillmentRules.HasConfirmDeadline(so)
            && AgriSustain.Application.Services.FulfillmentRules.PaidAt(so) is { } paidAt
            ? Utc(paidAt.AddHours(rules.FarmerConfirmHours))
            : null;

    private List<SellerOrderGroupDto> SellerOrders(Order o) => o.SellerOrders
        .OrderBy(so => so.SellerOrderId)
        .Select(so => new SellerOrderGroupDto(
            SellerOrderId: so.SellerOrderId,
            FarmerProfileId: so.FarmerProfileId,
            FarmName: so.SellerNameSnapshot ?? so.FarmerProfile.FarmName,
            FarmLocation: so.FarmerProfile.Address,
            SellerOrderCode: so.SellerOrderCode,
            Status: so.Status,
            FinalAmount: so.FinalAmount,
            Items: so.OrderItems
                .OrderBy(oi => oi.OrderItemId)
                .Select(Item)
                .ToList(),
            // UC-RC-04: what the customer may do to cancel this farm part.
            CancelMode: RetailCancelRules.Mode(o, so),
            CancelRequestStatus: so.CancelRequestStatus,
            CancelRequestReason: so.CancelRequestReason,
            ConfirmDeadline: ConfirmDeadline(so),
            DispatchDeadline: rules?.DispatchDeadline(so) is { } dispatchBy ? Utc(dispatchBy) : null,
            CancelResponseDeadline: rules?.CancelResponseDeadline(so) is { } answerBy ? Utc(answerBy) : null,
            // UC-RC-04: each farm ships its own parcel, so receipt is confirmed per farm part.
            CanConfirmReceived: AgriSustain.Application.Services.Orders.OrderTrackingService.CanConfirmReceipt(so)))
        .ToList();

    private static OrderItemDetailDto Item(OrderItem oi) => new(
        OrderItemId: oi.OrderItemId,
        ProductId: oi.ProductId,
        ProductName: oi.ProductNameSnapshot ?? oi.Product.ProductName,
        Quantity: oi.Quantity,
        Unit: oi.UnitSnapshot,
        UnitPrice: oi.UnitPriceSnapshot,
        SubTotal: oi.SubTotal,
        ImageUrl: oi.Product.ProductImages
            .OrderByDescending(image => image.IsPrimary)
            .ThenBy(image => image.DisplayOrder)
            .Select(image => image.ImageUrl)
            .FirstOrDefault(),
        IsReviewed: oi.ProductReview != null,
        Batches: oi.OrderItemBatchAllocations
            .OrderBy(a => a.AllocationSequence)
            .Select(a => new OrderItemBatchDto(
                a.HarvestBatch.BatchCode,
                a.AllocatedQuantity,
                a.HarvestBatch.ActualHarvestDate,
                a.HarvestBatch.CropSeason?.SeasonName,
                a.HarvestBatch.TraceabilityQrcode is { IsRevoked: false } qr
                    ? qr.TargetUrl : null))
            .ToList());

    private static string? TrackingNumber(Order o)
    {
        var numbers = o.SellerOrders.SelectMany(so => so.Shipments)
            .Select(s => s.TrackingNumber)
            .Where(number => !string.IsNullOrWhiteSpace(number))
            .Distinct()
            .ToList();
        return numbers.Count == 0 ? null : string.Join(", ", numbers);
    }

    private static DateTimeOffset Utc(DateTime value) =>
        new(DateTime.SpecifyKind(value, DateTimeKind.Utc));
}
