using AgriSustain.Application.Interfaces.Repositories;
using AgriSustain.Domain.Entities;
using AgriSustain.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace AgriSustain.Infrastructure.Repositories;

public sealed class OrderAutoCompleteRepository(AgriSustainContext context) : IOrderAutoCompleteRepository
{
    private static readonly string[] s_outForDelivery =
        ["Shipping", "Delivered", SellerOrder.StatusRefundPending, SellerOrder.StatusPartiallyRefunded];

    /// <inheritdoc />
    public async Task<IReadOnlyList<Order>> ShippedRetailOrdersAsync(DateTime shippedBefore, long afterOrderId,
        int limit, CancellationToken cancellationToken) =>
        await context.Orders
            .Where(o => o.OrderType == "Retail" && o.OrderId > afterOrderId
                && s_outForDelivery.Contains(o.OrderStatus)
                && (o.ExpectedDeliveryDate == null || o.ExpectedDeliveryDate <= shippedBefore
                    || o.SellerOrders.Any(so => so.Shipments.Any(s => s.DeliveredAt <= shippedBefore)))
                && o.SellerOrders.Any(so => so.Shipments.Any(s => s.ShippedAt != null && s.ShippedAt <= shippedBefore)))
            .OrderBy(o => o.OrderId)
            .Take(limit)
            .Include(o => o.SellerOrders).ThenInclude(so => so.DisputeTickets)
            .Include(o => o.SellerOrders).ThenInclude(so => so.Shipments)
            .AsSplitQuery()
            .ToListAsync(cancellationToken);

    public void AddNotification(Notification notification) => context.Notifications.Add(notification);
}
