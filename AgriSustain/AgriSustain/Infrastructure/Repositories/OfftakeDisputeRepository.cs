using AgriSustain.Domain.Entities;
using AgriSustain.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace AgriSustain.Infrastructure.Repositories;

/// <summary>UC-CS-03: data access for offtake delivery discrepancy tickets.</summary>
public sealed class OfftakeDisputeRepository(AgriSustainContext db)
{
    public const string Reason = "ContractDeliveryDiscrepancy";

    public Task<bool> CanReviewAsync(long userId, CancellationToken ct) =>
        db.Users.AnyAsync(x => x.UserId == userId && x.Status == "Active"
            && OfftakeReviewRepository.SupportRoles.Contains(x.Role), ct);

    public IQueryable<DisputeTicket> Tickets() =>
        db.DisputeTickets.Where(x => x.DisputeReason == Reason && x.B2bcontractId != null);

    /// <summary>Loads a ticket with everything needed to review it and to finalize acceptance and invoicing.</summary>
    public Task<DisputeTicket?> FindAsync(long ticketId, bool tracked, CancellationToken ct)
    {
        var query = Tickets();
        if (!tracked)
            query = query.AsNoTrackingWithIdentityResolution();
        return query
            .Include(t => t.SubmittedByUser)
            .Include(t => t.AssignedStaffUser)
            .Include(t => t.DisputeEvidences)
            .Include(t => t.DisputeEvidenceRequests)
            .Include(t => t.B2bcontract!).ThenInclude(c => c.FarmerProfile)
            .Include(t => t.B2bcontract!).ThenInclude(c => c.WholesaleBuyerProfile)
            .Include(t => t.SellerOrder!).ThenInclude(o => o.Shipments).ThenInclude(s => s.ShipmentItems)
                .ThenInclude(i => i.OrderItemBatchAllocation).ThenInclude(a => a.OrderItem)
            .Include(t => t.SellerOrder!).ThenInclude(o => o.Shipments).ThenInclude(s => s.ContractMilestone!)
                .ThenInclude(m => m.ContractVersion).ThenInclude(v => v.ContractLines)
            .Include(t => t.SellerOrder!).ThenInclude(o => o.Shipments).ThenInclude(s => s.ContractMilestone!)
                .ThenInclude(m => m.Invoices).ThenInclude(i => i.InvoiceLines)
            .Include(t => t.SellerOrder!).ThenInclude(o => o.Shipments).ThenInclude(s => s.ContractMilestone!)
                .ThenInclude(m => m.Invoices).ThenInclude(i => i.PaymentInvoiceAllocations)
            .Include(t => t.SellerOrder!).ThenInclude(o => o.Shipments).ThenInclude(s => s.ContractMilestone!)
                .ThenInclude(m => m.ContractDepositAllocations).ThenInclude(a => a.PaymentTransaction)
            .Include(t => t.SellerOrder!).ThenInclude(o => o.Shipments).ThenInclude(s => s.ContractMilestone!)
                .ThenInclude(m => m.ContractDepositAllocations).ThenInclude(a => a.PaymentInvoiceAllocations)
            .Include(t => t.SellerOrder!).ThenInclude(o => o.Shipments).ThenInclude(s => s.ContractMilestone!)
                .ThenInclude(m => m.Shipments).ThenInclude(s => s.ShipmentItems)
                .ThenInclude(i => i.OrderItemBatchAllocation).ThenInclude(a => a.OrderItem)
            .AsSplitQuery()
            .SingleOrDefaultAsync(t => t.DisputeTicketId == ticketId, ct);
    }

    /// <summary>Farmer-reply history recorded by UC-FAR-08 for this contract (read only).</summary>
    public Task<List<AuditLog>> RepliesAsync(long contractId, CancellationToken ct) =>
        db.AuditLogs.AsNoTracking()
            .Where(a => a.EntityType == "FarmerOfftakeContract" && a.EntityId == contractId && a.Action == "Discrepancy")
            .OrderByDescending(a => a.OccurredAt).ThenByDescending(a => a.AuditLogId).ToListAsync(ct);

    public Task<List<long>> ReviewersAsync(CancellationToken ct) =>
        db.Users.Where(u => u.Status == "Active" && OfftakeReviewRepository.SupportRoles.Contains(u.Role))
            .Select(u => u.UserId).ToListAsync(ct);

    public Task<Dictionary<long, string>> NamesAsync(IEnumerable<long> ids, CancellationToken ct)
    {
        var list = ids.Distinct().ToList();
        return db.Users.Where(u => list.Contains(u.UserId)).ToDictionaryAsync(u => u.UserId, u => u.FullName, ct);
    }

    /// <summary>Serializes concurrent decisions and evidence requests on one ticket.</summary>
    public async Task<bool> LockAsync(long ticketId, CancellationToken ct) =>
        await db.DisputeTickets.FromSqlInterpolated(
                $"SELECT * FROM dbo.DisputeTicket WITH (UPDLOCK,HOLDLOCK) WHERE DisputeTicketId={ticketId}")
            .AsNoTracking().AnyAsync(ct);

    public void AddNotification(Notification notification) => db.Notifications.Add(notification);

    public void AddAudit(AuditLog log) => db.AuditLogs.Add(log);
}
