using AgriSustain.Domain.Entities;

namespace AgriSustain.Application.Interfaces.Repositories;

/// <summary>Bank credits that name no order, for Finance Staff to link to a retail order (GBR-37).</summary>
public interface IUnmatchedTransferRepository
{
    Task<bool> IsFinanceStaffAsync(long userId, CancellationToken cancellationToken);

    /// <summary>Unlinked retail credits still Unmatched and not yet refunded, newest first (no tracking).</summary>
    Task<(int Total, IReadOnlyList<PaymentTransaction> Items)> ListAsync(int page, int pageSize,
        CancellationToken cancellationToken);

    /// <summary>The unlinked credit (tracked, with its refunds), or null when it is linked, refunded or not a retail credit.</summary>
    Task<PaymentTransaction?> FindUnlinkedAsync(long paymentId, CancellationToken cancellationToken);

    /// <summary>The order with this code (tracked, with its payments), or null.</summary>
    Task<Order?> FindOrderAsync(string orderCode, CancellationToken cancellationToken);

    Task<UserBankAccount?> DefaultAccountAsync(long userId, CancellationToken cancellationToken);

    void AddNotification(Notification notification);

    void AddAudit(AuditLog audit);

    Task SaveChangesAsync(CancellationToken cancellationToken);
}
