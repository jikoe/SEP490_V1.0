using AgriSustain.Domain.Entities;
using AgriSustain.Application.Services;
using AgriSustain.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace AgriSustain.Infrastructure.Repositories;

/// <summary>UC-WB-07: data access for offtake delivery dispute (DSP) tickets.</summary>
public sealed class OfftakeDisputeRepository(AgriSustainContext db)
{
    public const string Reason = "ContractDeliveryDiscrepancy";
    internal const string ReviewAuditEntity = "OfftakeDeliveryDispute";
    internal const string ReviewDeferredAction = "OfftakeDeliveryReviewDeferred";

    public IQueryable<DisputeTicket> Tickets() =>
        db.DisputeTickets.Where(x => x.DisputeReason == Reason && x.B2bcontractId != null);

    /// <summary>Loads a ticket with its contract parties and evidence.</summary>
    public Task<DisputeTicket?> FindAsync(long ticketId, bool tracked, CancellationToken ct)
    {
        var query = Tickets();
        if (!tracked)
            query = query.AsNoTrackingWithIdentityResolution();
        return query
            .Include(t => t.DisputeEvidences)
            .Include(t => t.DisputeEvidenceRequests)
            .Include(t => t.B2bcontract!).ThenInclude(c => c.FarmerProfile)
            .Include(t => t.B2bcontract!).ThenInclude(c => c.WholesaleBuyerProfile)
            .AsSplitQuery()
            .SingleOrDefaultAsync(t => t.DisputeTicketId == ticketId, ct);
    }

    public async Task<bool> LockAsync(long ticketId, CancellationToken ct)
    {
        var contractId = await Tickets().Where(t => t.DisputeTicketId == ticketId)
            .Select(t => t.B2bcontractId).SingleOrDefaultAsync(ct);
        return contractId.HasValue && await LockContractAsync(contractId.Value, ct);
    }

    public Task<bool> LockContractAsync(long contractId, CancellationToken ct) =>
        db.B2bcontracts.FromSqlInterpolated(
                $"SELECT * FROM dbo.B2BContract WITH (UPDLOCK,HOLDLOCK) WHERE B2BContractId={contractId}")
            .AsNoTracking().AnyAsync(ct);

    public Task<B2bcontract?> ContractAsync(long id, CancellationToken ct) =>
        db.B2bcontracts.Include(c => c.FarmerProfile).Include(c => c.WholesaleBuyerProfile)
            .SingleOrDefaultAsync(c => c.B2bcontractId == id, ct);

    public Task<long?> SingleShipmentAsync(long sellerOrderId, CancellationToken ct) =>
        db.Shipments.Where(s => s.SellerOrderId == sellerOrderId)
            .GroupBy(s => s.SellerOrderId).Where(g => g.Count() == 1)
            .Select(g => (long?)g.Min(s => s.ShipmentId)).SingleOrDefaultAsync(ct);

    public Task<List<AuditLog>> HistoryAsync(long contractId, CancellationToken ct) =>
        db.AuditLogs.AsNoTracking().Where(a => a.EntityType == "FarmerOfftakeContract" && a.EntityId == contractId
                && (a.Action == "Discrepancy" || a.Action == OfftakeDisputeService.MessageAction
                    || a.Action == OfftakeDisputeConversation.ReferralAction || a.Action == OfftakeDisputeConversation.DecisionAction))
            .OrderBy(a => a.OccurredAt).ThenBy(a => a.AuditLogId).ToListAsync(ct);

    public Task<AuditLog?> LatestReviewNoteAsync(long ticketId, CancellationToken ct) =>
        db.AuditLogs.AsNoTracking()
            .Where(log => log.EntityType == ReviewAuditEntity && log.EntityId == ticketId
                && log.Action == ReviewDeferredAction)
            .OrderByDescending(log => log.AuditLogId).FirstOrDefaultAsync(ct);

    public Task<List<long>> ReviewersAsync(CancellationToken ct) =>
        db.Users.Where(u => u.Status == "Active" && OfftakeReviewRepository.SupportRoles.Contains(u.Role))
            .Select(u => u.UserId).ToListAsync(ct);

    public Task<string?> ReviewerNameAsync(long id, CancellationToken ct) =>
        db.Users.AsNoTracking().Where(u => u.UserId == id).Select(u => u.FullName).SingleOrDefaultAsync(ct);

    public void AddNotification(Notification notification) => db.Notifications.Add(notification);

    public void AddAudit(AuditLog log) => db.AuditLogs.Add(log);
}
