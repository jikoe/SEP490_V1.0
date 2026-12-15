using AgriSustain.Domain.Entities;
using AgriSustain.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace AgriSustain.Infrastructure.Repositories;

public sealed class OfftakeDepositRefundRepository(AgriSustainContext db)
{
    public const string AuditEntity = "OfftakeDepositRefund";

    public IQueryable<RefundTransaction> Requests() =>
        db.RefundTransactions.Where(x =>
            x.DisputeTicketId == null
            && x.PaymentTransaction.B2bcontractId != null
            && (x.ContractTerminationRequestId != null
                || x.RequestKey.StartsWith("OFD:")
                || x.RequestKey.StartsWith("OFS:")));

    public IQueryable<PaymentTransaction> UnappliedDeposits() =>
        db.PaymentTransactions.Where(p => p.GatewayProvider == "SePay"
            && p.PaidAt != null && p.WebhookPayload != null
            && p.ContractMilestoneId != null && p.PaymentPurpose == "ContractDeposit"
            && (p.PaymentStatus == "Unmatched" || p.PaymentStatus == "AmountMismatch")
            && p.B2bcontract != null && p.B2bcontract.Status == "Cancelled"
            && (p.B2bcontract.CancellationReason == "DepositOverdue" || p.B2bcontract.CancellationReason == "BuyerCancelled"));

    public Task<B2bcontract?> RefundBasisAsync(long id, CancellationToken ct) =>
        db.B2bcontracts.Include(c => c.FarmerProfile).Include(c => c.WholesaleBuyerProfile)
            .Include(c => c.PaymentTransactions).ThenInclude(p => p.RefundTransactions)
            .Include(c => c.PaymentTransactions).ThenInclude(p => p.ContractDepositAllocations)
                .ThenInclude(a => a.PaymentInvoiceAllocations)
            .AsSplitQuery().SingleOrDefaultAsync(x => x.B2bcontractId == id, ct);

    public Task<List<long>> FinanceUsersAsync(CancellationToken ct) =>
        db.Users.Where(u => u.Role == "FinanceStaff" && u.Status == "Active")
            .Select(u => u.UserId).ToListAsync(ct);

    public void Queue(IEnumerable<RefundTransaction> refunds) => db.RefundTransactions.AddRange(refunds);

    public IQueryable<RefundTransaction> Details() =>
        Requests()
            .Include(x => x.ContractTerminationRequest)
            .Include(x => x.PaymentTransaction).ThenInclude(x => x.RefundTransactions)
            .Include(x => x.PaymentTransaction).ThenInclude(x => x.ContractDepositAllocations)
                .ThenInclude(x => x.PaymentInvoiceAllocations)
            .Include(x => x.PaymentTransaction).ThenInclude(x => x.B2bcontract!)
                .ThenInclude(x => x.FarmerProfile)
            .Include(x => x.PaymentTransaction).ThenInclude(x => x.B2bcontract!)
                .ThenInclude(x => x.WholesaleBuyerProfile)
            .AsSplitQuery();

    public Task<bool> ActiveAsync(long userId, string role, CancellationToken ct) =>
        db.Users.AnyAsync(x => x.UserId == userId && x.Role == role && x.Status == "Active", ct);

    public Task<UserBankAccount?> DefaultBankAsync(long owner, CancellationToken ct) =>
        db.UserBankAccounts.AsNoTracking()
            .Where(x => x.UserId == owner && x.IsDefault
                && x.VerificationStatus == "Verified" && x.BankCodeNavigation.IsActive)
            .OrderByDescending(x => x.VerifiedAt)
            .FirstOrDefaultAsync(ct);

    public Task<List<AuditLog>> HistoryAsync(long id, CancellationToken ct) =>
        db.AuditLogs.AsNoTracking()
            .Where(x => x.EntityType == AuditEntity && x.EntityId == id)
            .OrderBy(x => x.AuditLogId).ToListAsync(ct);

    public Task<bool> UsedDebitAsync(string trace, CancellationToken ct) =>
        db.AuditLogs.AnyAsync(x => x.TraceId == trace, ct);

    public async Task<bool> UsedBankReferenceAsync(
        string reference,
        long refundId,
        CancellationToken ct
    ) =>
        await db.RefundTransactions.AnyAsync(x =>
            x.RefundTransactionId != refundId && x.GatewayReference == reference, ct)
        || await db.FarmerPayouts.AnyAsync(p => p.BankTransferRef == reference, ct);

    public void Record(AuditLog audit) => db.AuditLogs.Add(audit);
    public void Notify(IEnumerable<Notification> notices) => db.Notifications.AddRange(notices);
}
