using AgriSustain.Application.Interfaces.Repositories;
using AgriSustain.Domain.Entities;
using AgriSustain.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace AgriSustain.Infrastructure.Repositories;

public sealed class UnmatchedTransferRepository(AgriSustainContext context) : IUnmatchedTransferRepository
{
    private IQueryable<PaymentTransaction> Unlinked => context.PaymentTransactions.Where(p =>
        p.OrderId == null && p.B2bsubscriptionId == null && p.PaymentStatus == "Unmatched"
        && p.PaymentPurpose == "RetailOrderPayment" && !p.RefundTransactions.Any());

    public Task<bool> IsFinanceStaffAsync(long userId, CancellationToken cancellationToken) =>
        context.Users.AnyAsync(u => u.UserId == userId && u.Status == "Active"
            && (u.Role == "FinanceStaff" || u.Role == "Finance Staff"), cancellationToken);

    public async Task<(int Total, IReadOnlyList<PaymentTransaction> Items)> ListAsync(int page, int pageSize,
        CancellationToken cancellationToken)
    {
        int total = await Unlinked.CountAsync(cancellationToken);
        var items = await Unlinked.AsNoTracking()
            .OrderByDescending(p => p.PaidAt).ThenByDescending(p => p.PaymentTransactionId)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .ToListAsync(cancellationToken);
        return (total, items);
    }

    public Task<PaymentTransaction?> FindUnlinkedAsync(long paymentId, CancellationToken cancellationToken) =>
        Unlinked.Include(p => p.RefundTransactions)
            .SingleOrDefaultAsync(p => p.PaymentTransactionId == paymentId, cancellationToken);

    public Task<Order?> FindOrderAsync(string orderCode, CancellationToken cancellationToken) =>
        context.Orders.Include(o => o.PaymentTransactions)
            .SingleOrDefaultAsync(o => o.OrderCode == orderCode, cancellationToken);

    public Task<UserBankAccount?> DefaultAccountAsync(long userId, CancellationToken cancellationToken) =>
        context.UserBankAccounts.AsNoTracking().SingleOrDefaultAsync(a =>
            a.UserId == userId && a.IsDefault && a.BankCodeNavigation.IsActive, cancellationToken);

    public void AddNotification(Notification notification) => context.Notifications.Add(notification);

    public void AddAudit(AuditLog audit) => context.AuditLogs.Add(audit);

    public Task SaveChangesAsync(CancellationToken cancellationToken) => context.SaveChangesAsync(cancellationToken);
}
