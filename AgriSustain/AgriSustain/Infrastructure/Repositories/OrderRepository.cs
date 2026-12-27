using AgriSustain.Application.Common;
using AgriSustain.Application.DTOs.Orders;
using AgriSustain.Application.Interfaces;
using AgriSustain.Application.Services;
using AgriSustain.Domain.Entities;
using AgriSustain.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace AgriSustain.Infrastructure.Repositories;

public sealed class OrderRepository(
    AgriSustainContext context,
    FulfillmentRules rules,
    TimeProvider clock
) : IOrderRepository
{
    private IQueryable<SellerOrder> Details() =>
        context
            .SellerOrders.Include(x => x.FarmerProfile)
            .ThenInclude(x => x.User)
            .Include(x => x.Order)
            .ThenInclude(x => x.BuyerUser)
            .Include(x => x.Order)
            .ThenInclude(x => x.PaymentTransactions)
            .ThenInclude(x => x.RefundTransactions)
            .Include(x => x.Order)
            .ThenInclude(x => x.SellerOrders)
            .ThenInclude(x => x.OrderItems)
            .ThenInclude(x => x.PreOrderReservation)
            .Include(x => x.OrderItems)
            .ThenInclude(x => x.Product)
            .ThenInclude(x => x.ProductImages)
            .Include(x => x.OrderItems)
            .ThenInclude(x => x.OrderItemBatchAllocations)
            .ThenInclude(x => x.HarvestBatch)
            .Include(x => x.Shipments)
            .ThenInclude(x => x.ShipmentItems)
            .Include(x => x.Shipments)
            .ThenInclude(x => x.ContractMilestone)
            .ThenInclude(x => x!.Invoices)
            .Include(x => x.OrderStatusHistories)
            .Include(x => x.DisputeTickets)
            .ThenInclude(x => x.DisputeEvidenceRequests)
            .AsSplitQuery();

    public async Task<IReadOnlyList<SellerOrder>> LoadBuyerPartsAsync(
        long buyerId,
        long sellerOrderId,
        CancellationToken cancellationToken
    )
    {
        var orderId = await context
            .SellerOrders.Where(x => x.SellerOrderId == sellerOrderId && x.Order.BuyerUserId == buyerId)
            .Select(x => (long?)x.OrderId)
            .SingleOrDefaultAsync(cancellationToken);
        return orderId is null
            ? []
            : await Details().Where(x => x.OrderId == orderId).ToListAsync(cancellationToken);
    }

    public Task<bool> IsApprovedFarmerAsync(long userId, CancellationToken cancellationToken) =>
        context.FarmerProfiles.AnyAsync(
            x => x.UserId == userId && x.VerificationStatus == "Approved",
            cancellationToken
        );

    public Task<SellerOrder?> GetOwnedAsync(
        long userId,
        long id,
        CancellationToken cancellationToken
    ) =>
        Details()
            .SingleOrDefaultAsync(
                x => x.SellerOrderId == id && x.FarmerProfile.UserId == userId,
                cancellationToken
            );

    public async Task<PageResult<SellerOrderResponse>> SearchOwnedAsync(
        long userId,
        SellerOrderQuery query,
        CancellationToken cancellationToken
    )
    {
        // UC-FAR-06 AF Pre-order: a pre-order still waiting for payment or harvest (or cancelled before allocation) is
        // followed on the Pre-Order Campaigns screen (UC-FAR-05); it is listed here once harvest is allocated (BR-PRE-04).
        var rows = Details()
            .AsNoTrackingWithIdentityResolution()
            .Where(x => x.FarmerProfile.UserId == userId)
            .Where(x => !x.Order.IsPreOrder || x.OrderItems.Any(item => item.OrderItemBatchAllocations.Any())
                || !(x.Status == "AwaitingHarvest" || x.Status == "PendingPayment" || x.Status == "Cancelled"));
        if (!string.IsNullOrWhiteSpace(query.Keyword))
        {
            rows = rows.Where(x =>
                x.SellerOrderCode.Contains(query.Keyword)
                || x.Order.OrderCode.Contains(query.Keyword)
                || x.Order.RecipientNameSnapshot.Contains(query.Keyword)
                || x.OrderItems.Any(item =>
                    item.OrderItemBatchAllocations.Any(allocation =>
                        allocation.HarvestBatch.BatchCode.Contains(query.Keyword)
                    )
                )
            );
        }

        if (!string.IsNullOrEmpty(query.Status))
        {
            rows = rows.Where(x => x.Status == query.Status);
        }

        if (!string.IsNullOrEmpty(query.OrderType))
        {
            rows = rows.Where(x => x.Order.OrderType == query.OrderType);
        }

        if (!string.IsNullOrEmpty(query.PaymentStatus))
        {
            bool paid = query.PaymentStatus == "Paid";
            rows = rows.Where(x => (x.B2bcontractId != null || x.Order.PaymentMethod == "Contract"
                ? x.Shipments.Any(s => s.ContractMilestone != null)
                    && !x.Shipments.Any(s => s.ContractMilestone != null
                        && (!s.ContractMilestone.Invoices.Any(i => i.InvoiceStatus == "Paid")
                            || s.ContractMilestone.Invoices.Any(i => i.InvoiceStatus != "Cancelled" && i.InvoiceStatus != "Paid")))
                : x.Order.PaymentTransactions.Any(p =>
                    p.PaymentStatus == "Success" || p.PaymentStatus == "Succeeded"
                    || p.PaymentStatus == "Paid" || p.PaymentStatus == "Completed")) == paid);
        }

        if (query.From.HasValue)
        {
            var from = query.From.Value.UtcDateTime;
            rows = rows.Where(x => x.Order.OrderDate >= from);
        }

        if (query.To.HasValue)
        {
            var to = query.To.Value.UtcDateTime;
            rows = rows.Where(x => x.Order.OrderDate < to);
        }

        int total = await rows.CountAsync(cancellationToken);
        var items = await rows.OrderByDescending(x => x.Order.OrderDate)
            .ThenByDescending(x => x.SellerOrderId)
            .Skip((query.Page - 1) * query.PageSize)
            .Take(query.PageSize)
            .ToListAsync(cancellationToken);
        return new PageResult<SellerOrderResponse>(
            items.Select(Map).ToList(),
            total,
            query.Page,
            query.PageSize
        );
    }

    private static readonly string[] s_capturedPayment = ["Success", "Succeeded", "Paid", "Completed"];

    /// <inheritdoc />
    public async Task<IReadOnlyList<long>> PaidUnconfirmedRetailSellerOrderIdsAsync(
        DateTime paidBefore,
        int limit,
        CancellationToken ct
    ) =>
        await context
            .SellerOrders.Where(x =>
                x.Status == "Pending"
                && x.B2bcontractId == null
                && x.Order.OrderType == "Retail"
                && !x.Order.IsPreOrder
                && x.Order.PaymentTransactions.Any(p =>
                    s_capturedPayment.Contains(p.PaymentStatus)
                    && (p.PaidAt ?? p.RequestedAt) <= paidBefore
                )
            )
            .OrderBy(x => x.SellerOrderId)
            .Select(x => x.SellerOrderId)
            .Take(limit)
            .ToListAsync(ct);

    /// <inheritdoc />
    public async Task<IReadOnlyList<long>> ConfirmedUndispatchedRetailSellerOrderIdsAsync(
        DateTime confirmedBefore,
        int limit,
        CancellationToken ct
    ) =>
        await context
            .SellerOrders.Where(x =>
                (x.Status == "Confirmed" || x.Status == "Preparing" || x.Status == "ReadyToShip" || x.Status == "Ready")
                && x.B2bcontractId == null
                && x.Order.OrderType == "Retail"
                && !x.Order.IsPreOrder
                && x.OrderStatusHistories.Any(h => h.NewStatus == "Confirmed" && h.OccurredAt <= confirmedBefore)
            )
            .OrderBy(x => x.SellerOrderId)
            .Select(x => x.SellerOrderId)
            .Take(limit)
            .ToListAsync(ct);

    /// <inheritdoc />
    public async Task<IReadOnlyList<long>> PendingCancelRequestSellerOrderIdsAsync(
        DateTime requestedBefore,
        int limit,
        CancellationToken ct
    ) =>
        await context
            .SellerOrders.Where(x =>
                x.CancelRequestStatus == SellerOrder.CancelRequested
                && x.CancelRequestedAt != null
                && x.CancelRequestedAt <= requestedBefore
            )
            .OrderBy(x => x.SellerOrderId)
            .Select(x => x.SellerOrderId)
            .Take(limit)
            .ToListAsync(ct);

    /// <inheritdoc />
    public async Task<IReadOnlyList<UndeliveredWaybill>> UndeliveredWaybillsAsync(
        long afterShipmentId,
        int limit,
        CancellationToken ct
    ) =>
        await context
            .Shipments.Where(x =>
                x.ShipmentId > afterShipmentId
                && x.TrackingNumber != null
                && (x.ShipmentStatus == "InTransit" || x.ShipmentStatus == "Shipping" || x.ShipmentStatus == "Failed")
                && x.SellerOrder.B2bcontractId == null
                && (x.SellerOrder.Status == "Shipping" || x.SellerOrder.Status == "InTransit"
                    || x.SellerOrder.Status == "DeliveryFailed")
            )
            .OrderBy(x => x.ShipmentId)
            .Select(x => new UndeliveredWaybill(x.ShipmentId, x.SellerOrderId, x.TrackingNumber!))
            .Take(limit)
            .ToListAsync(ct);

    /// <inheritdoc />
    public async Task<PageResult<FailedDeliveryRow>> SearchFailedDeliveriesAsync(string? keyword, int page,
        int pageSize, CancellationToken ct)
    {
        var rows = context.SellerOrders.AsNoTracking().Where(x =>
            (x.Status == "Shipping" || x.Status == "InTransit" || x.Status == "DeliveryFailed")
            && x.B2bcontractId == null
            && x.OrderStatusHistories.Any(h => h.NewStatus == "DeliveryFailed"));
        if (!string.IsNullOrWhiteSpace(keyword))
        {
            rows = rows.Where(x => x.SellerOrderCode.Contains(keyword) || x.Order.OrderCode.Contains(keyword)
                || x.Shipments.Any(s => s.TrackingNumber!.Contains(keyword)));
        }
        int total = await rows.CountAsync(ct);
        var items = await rows
            .Select(x => new
            {
                x.SellerOrderId, x.SellerOrderCode, x.Status, x.FarmerProfile.FarmName,
                x.Order.RecipientNameSnapshot,
                Tracking = x.Shipments.OrderByDescending(s => s.ShipmentId).Select(s => s.TrackingNumber).FirstOrDefault(),
                FailedAt = x.OrderStatusHistories
                    .Where(h => h.NewStatus == "DeliveryFailed" && h.OldStatus != "DeliveryFailed")
                    .Max(h => (DateTime?)h.OccurredAt)
            })
            .OrderByDescending(x => x.FailedAt).ThenByDescending(x => x.SellerOrderId)
            .Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        return new(items.Select(x => new FailedDeliveryRow(x.SellerOrderId, x.SellerOrderCode, x.Status, x.FarmName,
            x.RecipientNameSnapshot, x.Tracking, x.FailedAt)).ToList(), total, page, pageSize);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<string>?> WaybillsForPartyAsync(long userId, long sellerOrderId, CancellationToken ct) =>
        await context
            .SellerOrders.Where(x =>
                x.SellerOrderId == sellerOrderId
                && (x.Order.BuyerUserId == userId || x.FarmerProfile.UserId == userId)
            )
            .Select(x => x.Shipments.Where(s => s.TrackingNumber != null)
                .OrderBy(s => s.ShipmentId).Select(s => s.TrackingNumber!).ToList())
            .FirstOrDefaultAsync(ct);

    /// <inheritdoc />
    public Task<SellerOrder?> LoadForSystemAsync(long id, CancellationToken ct) =>
        Details().SingleOrDefaultAsync(x => x.SellerOrderId == id, ct);

    public Task<bool> HasRequestAsync(string requestKey, CancellationToken cancellationToken) =>
        context.AuditLogs.AnyAsync(
            x => x.EntityType == "SellerOrder" && x.TraceId == requestKey,
            cancellationToken
        );

    public async Task ReleasePurchaseHoldsAsync(
        SellerOrder order,
        CancellationToken cancellationToken
    )
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var reservations = await context
            .PreOrderReservations.Include(x => x.PreOrderCampaign)
            .Where(x =>
                x.OrderItem.SellerOrderId == order.SellerOrderId
                && (x.ReservationStatus == "Reserved" || x.ReservationStatus == "Confirmed")
            )
            .ToListAsync(cancellationToken);
        foreach (var reservation in reservations)
        {
            if (reservation.ReservationStatus == "Confirmed")
            {
                if (reservation.PreOrderCampaign.CommittedYield < reservation.Quantity)
                    throw new InvalidOperationException(
                        "Inconsistent committed preorder quantity."
                    );
                reservation.PreOrderCampaign.CommittedYield -= reservation.Quantity;
            }

            reservation.ReservationStatus = "Released";
        }

        bool allCancelled = order.Order.SellerOrders.All(x =>
            x.SellerOrderId == order.SellerOrderId || x.Status is "Cancelled" or "Rejected"
        );
        var vouchers = await context
            .VoucherRedemptions.Where(x =>
                x.OrderId == order.OrderId
                && x.Status == "Reserved"
                && (x.SellerOrderId == order.SellerOrderId || allCancelled)
            )
            .ToListAsync(cancellationToken);
        foreach (var voucher in vouchers)
        {
            voucher.Status = "Released";
            voucher.ReleasedAt = now;
        }

        if (allCancelled)
        {
            var entries = await context
                .RewardPointEntries.Where(x => x.OrderId == order.OrderId)
                .ToListAsync(cancellationToken);
            long held = entries.Sum(x => x.HeldDelta ?? 0);
            string key = $"seller-cancel:{order.OrderId}:points";
            if (held > 0 && !entries.Any(x => x.RequestKey == key))
            {
                context.RewardPointEntries.Add(
                    new RewardPointEntry
                    {
                        UserId = order.Order.BuyerUserId,
                        OrderId = order.OrderId,
                        EntryType = "Release",
                        Points = checked((int)held),
                        AvailableDelta = held,
                        HeldDelta = -held,
                        RequestKey = key,
                        OccurredAt = now,
                    }
                );
            }
        }
    }

    public async Task QueueFinanceReviewAsync(
        SellerOrder order,
        long actorId,
        CancellationToken cancellationToken
    )
    {
        var recipients = await context
            .Users.Where(user =>
                user.Status == "Active"
                && (user.Role == "FinanceStaff" || user.Role == "Finance Staff")
            )
            .Select(user => user.UserId)
            .ToListAsync(cancellationToken);
        foreach (long recipient in recipients)
        {
            Notify(
                recipient,
                "Yêu cầu đối soát hoàn tiền",
                $"Đơn {order.SellerOrderCode} đã hủy sau khi thu tiền; cần duyệt hoàn tiền.",
                order.SellerOrderId
            );
        }

        AddAudit(
            new AuditLog
            {
                PerformedByUserId = actorId,
                EntityType = "SellerOrder",
                EntityId = order.SellerOrderId,
                Action = "RefundReviewRequested",
                NewValue = "PendingFinanceReview",
                OccurredAt = clock.GetUtcNow().UtcDateTime,
            }
        );
    }

    public async Task NotifySupportAsync(
        long sellerOrderId,
        string content,
        CancellationToken cancellationToken
    )
    {
        var recipients = await context
            .Users.Where(user =>
                user.Status == "Active"
                && (user.Role == "CustomerSupport" || user.Role == "Customer Support")
            )
            .Select(user => user.UserId)
            .ToListAsync(cancellationToken);
        foreach (long userId in recipients)
            Notify(userId, "Yêu cầu hỗ trợ đơn hàng", content, sellerOrderId);
    }

    public void AddMovement(InventoryMovement movement) => context.InventoryMovements.Add(movement);

    public void AddAudit(AuditLog audit) => context.AuditLogs.Add(audit);

    public void AddEvidence(DisputeEvidence evidence) => context.DisputeEvidences.Add(evidence);

    public void Notify(long userId, string title, string content, long sellerOrderId) =>
        context.Notifications.Add(
            new Notification
            {
                UserId = userId,
                Title = title,
                Content = content,
                NotificationType = "Order",
                DeliveryChannel = "InApp",
                DeliveryStatus = "Sent",
                RelatedRecordType = "SellerOrder",
                RelatedRecordId = sellerOrderId,
                SentAt = clock.GetUtcNow().UtcDateTime,
            }
        );

    public SellerOrderResponse Map(SellerOrder order)
    {
        bool paid = rules.PaymentSatisfied(order);
        bool allocated = rules.AllocationsValid(order);
        bool contract = order.B2bcontractId.HasValue || ContractOrderPayment.AppliesTo(order.Order);
        var completed = order
            .Order.PaymentTransactions.SelectMany(p => p.RefundTransactions)
            .Where(r =>
                r.RequestKey.StartsWith($"farmer-reject:{order.SellerOrderId}:")
                && r.RefundStatus is "Completed" or "Succeeded" or "Success"
            )
            .ToList();
        bool isRefunded = completed.Sum(r => r.Amount) > 0;
        return new SellerOrderResponse(
            order.SellerOrderId,
            order.SellerOrderCode,
            order.OrderId,
            order.Order.OrderCode,
            order.Order.OrderType,
            order.Order.OrderDate,
            order.Status,
            order.Order.OrderStatus,
            order.Order.RecipientNameSnapshot,
            FulfillmentRules.MaskPhone(order.Order.RecipientPhoneSnapshot),
            order.Order.ShippingAddress,
            order.Order.OrderNotes,
            order.Subtotal,
            order.DiscountShare,
            order.DeliveryFee,
            order.FinalAmount,
            contract ? ContractOrderPayment.Status([order]) : paid ? "Paid" : "AwaitingPayment",
            rules.VerifiedPayment(order),
            rules.RequiredPayment(order),
            order.DeliveredAt,
            order.DeliveredAt?.AddHours(48),
            order.ReceivedAt,
            FulfillmentRules.Version(order),
            !contract && order.Status == "Pending" && paid && allocated,
            !contract && FulfillmentRules.IsConfirmed(order.Status) && paid && allocated,
            !contract && FulfillmentRules.IsReady(order.Status) && paid && allocated,
            !contract && FulfillmentRules.IsBeforeShipping(order.Status),
            order
                .OrderItems.Select(item => new OrderLineResponse(
                    item.OrderItemId,
                    item.ProductNameSnapshot ?? item.Product.ProductName,
                    item.UnitSnapshot,
                    item.Quantity,
                    item.UnitPriceSnapshot,
                    item.SubTotal,
                    item.Product.ProductImages.FirstOrDefault(x => x.IsPrimary)?.ImageUrl,
                    item.OrderItemBatchAllocations.Select(a => new AllocationResponse(
                            a.HarvestBatch.BatchCode,
                            a.HarvestBatch.ExpirationDate,
                            a.AllocatedQuantity,
                            a.AllocationStatus,
                            a.HarvestBatch.Status
                        ))
                        .ToList()
                ))
                .ToList(),
            order
                .Shipments.Select(x => new ShipmentResponse(
                    x.ShipmentId,
                    x.ShipmentStatus,
                    x.ShippedAt,
                    x.DeliveredAt,
                    x.ReceivedAt,
                    x.TrackingNumber
                ))
                .ToList(),
            order
                .OrderStatusHistories.OrderBy(x => x.OccurredAt)
                .Select(x => new TimelineResponse(x.OldStatus, x.NewStatus, x.OccurredAt, FulfillmentRules.HistoryReason(x.Reason)))
                .ToList(),
            order
                .DisputeTickets.Select(x => new ComplaintResponse(
                    x.DisputeTicketId,
                    x.DisputeReason,
                    x.Description,
                    x.TicketStatus,
                    x.RefundAmount,
                    x.ResolutionNotes,
                    x.DisputeEvidenceRequests.Where(r =>
                            r.RequestedPartyUserId == order.FarmerProfile.UserId
                        )
                        .Select(r => new EvidenceRequestResponse(
                            r.EvidenceRequestId,
                            r.RequestedAt,
                            r.DueAt,
                            r.RequestStatus,
                            r.RespondedAt,
                            r.Instructions
                        ))
                        .ToList()
                ))
                .ToList(),
            order.Order.VoucherCodeSnapshot,
            null,
            null,
            null,
            isRefunded,
            OrderRefundService.CalculateRefundableAmount(rules, order, SellerAllocations(order)),
            completed.Sum(r => r.Amount),
            context.Notifications.Local.Any(n =>
                n.NotificationType == "FarmerOrderUpdate"
                && n.RelatedRecordId == order.SellerOrderId
                && n.DeliveryStatus != "Sent"
            )
                || context
                    .Notifications.AsNoTracking()
                    .Any(n =>
                        n.NotificationType == "FarmerOrderUpdate"
                        && n.RelatedRecordId == order.SellerOrderId
                        && n.DeliveryStatus != "Sent"
                    ),
            PaymentMethod: contract ? "Contract" : order.Order.PaymentMethod,
            CancelRequestStatus: order.CancelRequestStatus,
            CancelRequestReason: order.CancelRequestReason,
            ConfirmDeadline: rules.ConfirmDeadline(order),
            DispatchDeadline: rules.DispatchDeadline(order),
            CancelResponseDeadline: rules.CancelResponseDeadline(order)
        );
    }

    public Task<UserBankAccount?> LoadPaymentContextAsync(
        SellerOrder order,
        CancellationToken ct
    ) =>
        context
            .UserBankAccounts.AsNoTracking()
            .SingleOrDefaultAsync(
                a =>
                    a.UserId == order.Order.BuyerUserId
                    && a.IsDefault
                    && a.BankCodeNavigation.IsActive,
                ct
            );

    public void SaveRefundResultAsync(RefundTransaction refund) =>
        context.RefundTransactions.Add(refund);

    public void SaveNotificationsAsync(Notification notification) =>
        context.Notifications.Add(notification);

    private List<PaymentInvoiceAllocation> SellerAllocations(SellerOrder order)
    {
        var ids = order
            .Order.PaymentTransactions.Select(payment => payment.PaymentTransactionId)
            .ToArray();
        return context
            .PaymentInvoiceAllocations.AsNoTracking()
            .Where(allocation =>
                allocation.Invoice.SellerOrderId == order.SellerOrderId
                && ids.Contains(allocation.PaymentTransactionId)
            )
            .ToList();
    }

    public async Task<bool> NotificationKeyExistsAsync(string payloadKey, CancellationToken ct) =>
        context.Notifications.Local.Any(n => n.PayloadJson == payloadKey)
        || await context.Notifications.AnyAsync(
            n => n.NotificationType == "FarmerOrderUpdate" && n.PayloadJson == payloadKey,
            ct
        );

    public async Task RequeueFailedOrderNotificationsAsync(string keyPrefix, CancellationToken ct)
    {
        var failed = await context
            .Notifications.Where(n =>
                n.NotificationType == "FarmerOrderUpdate"
                && n.PayloadJson != null
                && n.PayloadJson.StartsWith(keyPrefix)
                && n.DeliveryStatus == "Failed"
            )
            .ToListAsync(ct);
        foreach (var row in failed)
            row.DeliveryStatus = "Pending";
        await context.SaveChangesAsync(ct);
    }

    // Tracked with their refunds: the new refund requests are added to these allocations.
    public async Task<IReadOnlyList<PaymentInvoiceAllocation>> GetSellerAllocationsAsync(
        long sellerOrderId,
        IReadOnlyCollection<long> paymentIds,
        CancellationToken ct
    ) =>
        await context
            .PaymentInvoiceAllocations.Include(a => a.RefundTransactions)
            .Where(a =>
                a.Invoice.SellerOrderId == sellerOrderId
                && paymentIds.Contains(a.PaymentTransactionId)
            )
            .OrderBy(a => a.PaymentInvoiceAllocationId)
            .ToListAsync(ct);

    public async Task<IReadOnlyList<long>> GetActiveFinanceUserIdsAsync(CancellationToken ct) =>
        await context
            .Users.AsNoTracking()
            .Where(user =>
                user.Status == "Active"
                && (user.Role == "FinanceStaff" || user.Role == "Finance Staff")
            )
            .Select(user => user.UserId)
            .ToListAsync(ct);

    /// <summary>UC-RC-09: tracked reservations get their campaign (and its product) through navigation fix-up.</summary>
    public Task LoadPreOrderCampaignsAsync(SellerOrder order, CancellationToken ct) =>
        context
            .PreOrderReservations.Where(x => x.OrderItem.SellerOrderId == order.SellerOrderId)
            .Include(x => x.PreOrderCampaign)
            .ThenInclude(x => x.Product)
            .LoadAsync(ct);
}
