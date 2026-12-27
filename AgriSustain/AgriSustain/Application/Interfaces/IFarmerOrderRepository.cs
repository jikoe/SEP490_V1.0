using AgriSustain.Application.Common;
using AgriSustain.Application.DTOs.Orders;
using AgriSustain.Domain.Entities;

namespace AgriSustain.Application.Interfaces;

public interface IFarmerOrderRepository
{
    Task<PageResult<SellerOrderResponse>> SearchOwnedAsync(
        long userId,
        SellerOrderQuery query,
        CancellationToken cancellationToken
    );
    Task<SellerOrder?> GetOwnedAsync(long userId, long id, CancellationToken cancellationToken);
    Task<bool> HasRequestAsync(string requestKey, CancellationToken cancellationToken);
    Task<bool> IsApprovedFarmerAsync(long userId, CancellationToken cancellationToken);
    Task ReleasePurchaseHoldsAsync(SellerOrder order, CancellationToken cancellationToken);
    Task QueueFinanceReviewAsync(
        SellerOrder order,
        long actorId,
        CancellationToken cancellationToken
    );
    Task NotifySupportAsync(
        long sellerOrderId,
        string content,
        CancellationToken cancellationToken
    );
    void AddMovement(InventoryMovement movement);
    void AddAudit(AuditLog audit);
    void Notify(long userId, string title, string content, long sellerOrderId);
    void AddEvidence(DisputeEvidence evidence);
    SellerOrderResponse Map(SellerOrder order);
    Task<UserBankAccount?> LoadPaymentContextAsync(SellerOrder order, CancellationToken ct) =>
        throw new NotSupportedException("Refund destination loading is not implemented.");
    void SaveRefundResultAsync(RefundTransaction refund) =>
        throw new NotSupportedException("Refund persistence is not implemented.");
    void SaveNotificationsAsync(Notification notification) =>
        throw new NotSupportedException("Notification persistence is not implemented.");

    /// <summary>True when a notification with this event key is queued or stored (one per channel).</summary>
    Task<bool> NotificationKeyExistsAsync(string payloadKey, CancellationToken ct) =>
        throw new NotSupportedException("Notification lookup is not implemented.");

    /// <summary>Sets failed order e-mails whose key starts with the prefix back to Pending and saves.</summary>
    Task RequeueFailedOrderNotificationsAsync(string keyPrefix, CancellationToken ct) =>
        Task.CompletedTask;

    /// <summary>Invoice allocations of the seller order paid by the given payments, with their refunds.</summary>
    Task<IReadOnlyList<PaymentInvoiceAllocation>> GetSellerAllocationsAsync(
        long sellerOrderId,
        IReadOnlyCollection<long> paymentIds,
        CancellationToken ct
    ) => throw new NotSupportedException("Allocation loading is not implemented.");

    /// <summary>Active Finance Staff who receive new manual refund requests.</summary>
    Task<IReadOnlyList<long>> GetActiveFinanceUserIdsAsync(CancellationToken ct) =>
        throw new NotSupportedException("Finance staff lookup is not implemented.");
    /// <summary>UC-RC-04: every farm part of the order that holds this seller order, when the buyer owns it.</summary>
    Task<IReadOnlyList<SellerOrder>> LoadBuyerPartsAsync(long buyerId, long sellerOrderId, CancellationToken ct) =>
        throw new NotSupportedException("Buyer order loading is not implemented.");
    /// <summary>
    /// GBR-38: ids of retail seller orders still waiting for the farm (Pending, not pre-order, not contract) whose
    /// order has a captured payment made at or before <paramref name="paidBefore"/>, oldest first.
    /// </summary>
    Task<IReadOnlyList<long>> PaidUnconfirmedRetailSellerOrderIdsAsync(
        DateTime paidBefore,
        int limit,
        CancellationToken ct
    ) => throw new NotSupportedException("Confirm deadline lookup is not implemented.");

    /// <summary>
    /// GBR-39: ids of confirmed retail seller orders that have not left the farm (Confirmed, Preparing or Ready to
    /// Ship; not pre-order, not contract) and were confirmed at or before <paramref name="confirmedBefore"/>.
    /// </summary>
    Task<IReadOnlyList<long>> ConfirmedUndispatchedRetailSellerOrderIdsAsync(
        DateTime confirmedBefore,
        int limit,
        CancellationToken ct
    ) => throw new NotSupportedException("Dispatch deadline lookup is not implemented.");

    /// <summary>
    /// BR-CN-02: ids of seller orders with a cancellation request still pending since
    /// <paramref name="requestedBefore"/> or earlier.
    /// </summary>
    Task<IReadOnlyList<long>> PendingCancelRequestSellerOrderIdsAsync(
        DateTime requestedBefore,
        int limit,
        CancellationToken ct
    ) => throw new NotSupportedException("Cancel request lookup is not implemented.");

    /// <summary>
    /// Waybills of dispatched seller orders (not contracts) the carrier has not finished, by shipment id after
    /// <paramref name="afterShipmentId"/>.
    /// </summary>
    Task<IReadOnlyList<UndeliveredWaybill>> UndeliveredWaybillsAsync(
        long afterShipmentId,
        int limit,
        CancellationToken ct
    ) => throw new NotSupportedException("Waybill lookup is not implemented.");

    /// <summary>Waybills of the seller order when the user is its buyer or its farm; null otherwise.</summary>
    Task<IReadOnlyList<string>?> WaybillsForPartyAsync(long userId, long sellerOrderId, CancellationToken ct) =>
        throw new NotSupportedException("Waybill lookup is not implemented.");

    /// <summary>
    /// Dispatched seller orders (not contracts) whose delivery failed at least once and is not finished, latest first.
    /// An order back in Shipping stays listed: the carrier takes a redelivery request while it holds the parcel again.
    /// </summary>
    Task<PageResult<FailedDeliveryRow>> SearchFailedDeliveriesAsync(string? keyword, int page, int pageSize,
        CancellationToken ct) => throw new NotSupportedException("Failed delivery search is not implemented.");

    /// <summary>Loads a seller order with the same context as a farm action, for a system job (no owner check).</summary>
    Task<SellerOrder?> LoadForSystemAsync(long id, CancellationToken ct) =>
        throw new NotSupportedException("System order loading is not implemented.");

    Task<SellerOrder?> LoadOwnedContextAsync(long actorId, long id, CancellationToken ct) =>
        GetOwnedAsync(actorId, id, ct);
    Task SaveFulfillmentAsync(SellerOrder order, IUnitOfWork unitOfWork, CancellationToken ct) =>
        unitOfWork.CommitAsync(ct);

    /// <summary>UC-RC-09: loads the pre-order campaign of each pre-order item of the seller order (navigation fix-up).</summary>
    Task LoadPreOrderCampaignsAsync(SellerOrder order, CancellationToken ct) => Task.CompletedTask;
}

/// <summary>A waybill whose delivery status is still open.</summary>
public sealed record UndeliveredWaybill(long ShipmentId, long SellerOrderId, string TrackingNumber);
