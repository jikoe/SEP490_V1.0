using AgriSustain.Domain.Entities;
using AgriSustain.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace AgriSustain.Infrastructure.Repositories;

/// <summary>UC-WB-07: data access for offtake delivery dispute (DSP) tickets.</summary>
public sealed class OfftakeDisputeRepository(AgriSustainContext db)
{
    public const string Reason = "ContractDeliveryDiscrepancy";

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
            .Include(t => t.B2bcontract!).ThenInclude(c => c.FarmerProfile)
            .Include(t => t.B2bcontract!).ThenInclude(c => c.WholesaleBuyerProfile)
            .AsSplitQuery()
            .SingleOrDefaultAsync(t => t.DisputeTicketId == ticketId, ct);
    }

    /// <summary>Serializes concurrent decisions and evidence requests on one ticket.</summary>
    public async Task<bool> LockAsync(long ticketId, CancellationToken ct) =>
        await db.DisputeTickets.FromSqlInterpolated(
                $"SELECT * FROM dbo.DisputeTicket WITH (UPDLOCK,HOLDLOCK) WHERE DisputeTicketId={ticketId}")
            .AsNoTracking().AnyAsync(ct);

    public void AddNotification(Notification notification) => db.Notifications.Add(notification);

    public void AddAudit(AuditLog log) => db.AuditLogs.Add(log);
}
