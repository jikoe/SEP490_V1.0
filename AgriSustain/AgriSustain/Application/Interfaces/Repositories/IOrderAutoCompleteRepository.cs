using AgriSustain.Domain.Entities;

namespace AgriSustain.Application.Interfaces.Repositories;

/// <summary>Data access for completing retail orders the RetailCustomer never confirmed (GBR-33).</summary>
public interface IOrderAutoCompleteRepository
{
    /// <summary>
    /// Loads (tracked) up to <paramref name="limit"/> retail orders with an id above <paramref name="afterOrderId"/>
    /// that are out for delivery, were dispatched at or before <paramref name="shippedBefore"/> and whose expected
    /// delivery date is not after it, with seller orders, shipments and complaints.
    /// </summary>
    Task<IReadOnlyList<Order>> ShippedRetailOrdersAsync(DateTime shippedBefore, long afterOrderId, int limit,
        CancellationToken cancellationToken);

    void AddNotification(Notification notification);
}
