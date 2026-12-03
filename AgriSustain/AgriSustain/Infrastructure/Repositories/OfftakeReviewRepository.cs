using AgriSustain.Domain.Entities;
using AgriSustain.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace AgriSustain.Infrastructure.Repositories;

public sealed class OfftakeReviewRepository(AgriSustainContext db)
{
    public static readonly string[] SupportRoles = ["CustomerSupport", "Customer Support", "DisputeOfficer"];

    public Task<bool> CanReviewAsync(long userId, CancellationToken ct) =>
        db.Users.AnyAsync(x => x.UserId == userId && x.Status == "Active" && SupportRoles.Contains(x.Role), ct);

    public IQueryable<ContractTerminationRequest> Requests() =>
        db.ContractTerminationRequests.Where(x => x.RequestKind == "Violation" || x.RequestKind == "Breach");

    public Task<ContractTerminationRequest?> FindAsync(long requestId, bool tracked, CancellationToken ct)
    {
        var query = Requests();
        if (!tracked)
            query = query.AsNoTracking();
        return query.Include(x => x.RequestedByUser)
            .Include(x => x.B2bcontract).ThenInclude(x => x.FarmerProfile)
            .Include(x => x.B2bcontract).ThenInclude(x => x.WholesaleBuyerProfile)
            .Include(x => x.B2bcontract).ThenInclude(x => x.ContractVersions).ThenInclude(x => x.ContractMilestones)
            .Include(x => x.B2bcontract).ThenInclude(x => x.PaymentTransactions).ThenInclude(x => x.RefundTransactions)
            .Include(x => x.B2bcontract).ThenInclude(x => x.PaymentTransactions)
            .ThenInclude(x => x.ContractDepositAllocations).ThenInclude(x => x.PaymentInvoiceAllocations)
            .AsSplitQuery().SingleOrDefaultAsync(x => x.ContractTerminationRequestId == requestId, ct);
    }

    public Task<ContractTerminationReview?> GetDecisionAsync(long requestId, CancellationToken ct) =>
        db.Set<ContractTerminationReview>().AsNoTracking()
            .SingleOrDefaultAsync(x => x.ContractTerminationRequestId == requestId, ct);

    public Task<string?> ReviewerNameAsync(long id, CancellationToken ct) =>
        db.Users.Where(x => x.UserId == id).Select(x => x.FullName).SingleOrDefaultAsync(ct);

    public Task<List<long>> FinanceUsersAsync(CancellationToken ct) =>
        db.Users.Where(x => x.Status == "Active" && x.Role == "FinanceStaff").Select(x => x.UserId).ToListAsync(ct);

    public Task<List<DisputeEvidence>> RelatedEvidenceAsync(long contractId, long farmer, long buyer, CancellationToken ct) =>
        db.DisputeEvidences.AsNoTracking()
            .Where(x => x.DisputeTicket.B2bcontractId == contractId
                && (x.SubmittedByUserId == farmer || x.SubmittedByUserId == buyer))
            .OrderBy(x => x.SubmittedAt).ThenBy(x => x.DisputeEvidenceId).ToListAsync(ct);

    public Task LockContractAsync(long contractId, CancellationToken ct) =>
        db.B2bcontracts.FromSqlInterpolated(
                $"SELECT * FROM dbo.B2BContract WITH (UPDLOCK,HOLDLOCK) WHERE B2BContractId={contractId}")
            .AsNoTracking().SingleAsync(ct);

    public async Task<bool> IsLatestAsync(long contractId, long requestId, CancellationToken ct) =>
        await db.ContractTerminationRequests.Where(x => x.B2bcontractId == contractId)
            .OrderByDescending(x => x.RequestedAt).ThenByDescending(x => x.ContractTerminationRequestId)
            .Select(x => x.ContractTerminationRequestId).FirstAsync(ct) == requestId;

    public void Record(ContractTerminationReview decision, AuditLog audit, IEnumerable<Notification> notices)
    {
        db.Add(decision);
        db.AuditLogs.Add(audit);
        db.Notifications.AddRange(notices);
    }
}
