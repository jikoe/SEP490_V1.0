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

    public IQueryable<OfftakeTerminationEvidence> EvidenceEntries() =>
        db.Set<OfftakeTerminationEvidence>().AsNoTracking();

    public Task<List<OfftakeTerminationEvidence>> EvidenceEntriesAsync(
        long requestId, CancellationToken ct) =>
        EvidenceEntries().Where(x => x.ContractTerminationRequestId == requestId)
            .OrderBy(x => x.OfftakeTerminationEvidenceId).ToListAsync(ct);

    public Task<bool> ActivePartyAsync(long userId, CancellationToken ct) =>
        db.Users.AnyAsync(u => u.UserId == userId && u.Status == "Active"
            && (u.Role == "Farmer" || u.Role == "WholesaleBuyer"), ct);

    public Task<List<long>> SupportUsersAsync(CancellationToken ct) =>
        db.Users.Where(x => x.Status == "Active" && SupportRoles.Contains(x.Role))
            .Select(x => x.UserId).ToListAsync(ct);

    public void AddEvidence(OfftakeTerminationEvidence value) => db.Add(value);
    public IQueryable<B2bcontract> Contracts() => db.B2bcontracts;

    public Task<B2bcontract?> ContractAsync(long id, CancellationToken ct, bool tracked = false)
    {
        var query = tracked ? db.B2bcontracts : db.B2bcontracts.AsNoTracking();
        return query.Include(x => x.FarmerProfile).Include(x => x.WholesaleBuyerProfile)
            .Include(x => x.ContractVersions).ThenInclude(x => x.ContractMilestones)
            .AsSplitQuery().SingleOrDefaultAsync(x => x.B2bcontractId == id, ct);
    }

    public Task<List<AuditLog>> ScheduleHistoryAsync(long id, CancellationToken ct) =>
        db.AuditLogs.AsNoTracking().Where(x => x.EntityType == "FarmerOfftakeContract"
            && x.EntityId == id && (x.Action == "Delay" || x.Action == "ScheduleDecision"))
            .OrderBy(x => x.AuditLogId).ToListAsync(ct);

    public Task<List<AuditLog>> BuyerDeliveryProposalHistoryAsync(long id, CancellationToken ct) =>
        OfftakeRepository.DeliveryProposalAudit(db.AuditLogs.AsNoTracking(), id)
            .OrderBy(x => x.AuditLogId).ToListAsync(ct);

    public void RecordAction(AuditLog audit) => db.AuditLogs.Add(audit);
    public void Notify(IEnumerable<Notification> notices) => db.Notifications.AddRange(notices);

    public void Record(ContractTerminationReview decision, AuditLog audit, IEnumerable<Notification> notices)
    {
        db.Add(decision);
        db.AuditLogs.Add(audit);
        db.Notifications.AddRange(notices);
    }
}
