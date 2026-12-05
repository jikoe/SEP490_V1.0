using System.Text.Json;
using AgriSustain.Application.Common;
using AgriSustain.Application.DTOs.Offtake;
using AgriSustain.Application.Interfaces;
using AgriSustain.Domain.Entities;
using AgriSustain.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;

namespace AgriSustain.Application.Services;

/// <summary>
/// UC-WB-07 delivery dispute (DSP) between the Farmer and the WholesaleBuyer. One ticket exists per shipment.
/// The two parties exchange explanations and evidence on the same ticket and settle it themselves; there is
/// no Customer Support escalation. The 48-hour window only reminds the party that owes a reply: passing it
/// marks the case "Unresolved" and never settles quantities on its own.
/// </summary>
public sealed class OfftakeDisputeService(
    OfftakeDisputeRepository repository,
    IUseCaseUnitOfWork unitOfWork,
    ICurrentActor actor,
    IFarmerComplaintFiles files,
    TimeProvider clock)
{
    public const string MessageAction = "DeliveryDisputeMessage";
    public static readonly TimeSpan ReplyWindow = TimeSpan.FromHours(48);

    /// <summary>
    /// UC-WB-07: either party adds a message (and up to 5 files) to the shared ticket. The other party is notified.
    /// </summary>
    public async Task<FeatureResult<object>> SubmitPartyEvidenceAsync(
        long id, OfftakeDisputePartyEvidenceInput input, CancellationToken ct)
    {
        var note = input.Note?.Trim();
        if (note is not { Length: >= 1 and <= 2000 })
            return Field(nameof(input.Note), OfftakeDisputeMessages.PartyNote);
        var evidence = input.Evidence ?? [];
        if (evidence.Count > 5 || evidence.Distinct().Count() != evidence.Count)
            return Field(nameof(input.Evidence), OfftakeDisputeMessages.PartyFiles);
        try
        {
            await using var tx = await unitOfWork.BeginAsync(ct);
            if (!await repository.LockAsync(id, ct))
                return Fail("NOT_FOUND", OfftakeDisputeMessages.NotFound);
            var ticket = await repository.FindAsync(id, tracked: true, ct);
            var contract = ticket?.B2bcontract;
            if (ticket is null || contract is null
                || (contract.FarmerProfile.UserId != actor.UserId && contract.WholesaleBuyerProfile.UserId != actor.UserId))
                return Fail("NOT_FOUND", OfftakeDisputeMessages.NotFound);
            if (!OfftakeContractRules.OpenDispute(ticket))
                return Fail("CONFLICT", OfftakeDisputeMessages.Closed);
            foreach (var url in evidence)
            {
                if (string.IsNullOrWhiteSpace(url) || !await files.IsValidOwnedAsync(actor.UserId, url, ct))
                    return Field(nameof(input.Evidence), OfftakeDisputeMessages.PartyFiles);
            }

            var now = clock.GetUtcNow().UtcDateTime;
            var open = ticket.DisputeEvidenceRequests.Where(r => r.IsOpenFor(actor.UserId)
                && (r.DueAt == null || r.DueAt > now)).OrderBy(r => r.RequestedAt).ToList();
            if (open.Count > 0 && evidence.Count == 0)
                return Field(nameof(input.Evidence), OfftakeWorkflowMessages.SharedDeliveryEvidence);
            ticket.LastPartyReplyAt = now;
            ticket.LastPartyReplyByUserId = actor.UserId;

            // The message itself is kept in the audit trail; only uploaded files become DisputeEvidence rows.
            foreach (var url in evidence)
            {
                ticket.DisputeEvidences.Add(new DisputeEvidence
                {
                    SubmittedByUserId = actor.UserId,
                    FileUrl = url,
                    Description = note,
                    SubmittedAt = now,
                });
            }
            var otherParty = actor.UserId == contract.FarmerProfile.UserId
                ? contract.WholesaleBuyerProfile.UserId : contract.FarmerProfile.UserId;
            foreach (var notice in OfftakeContractNotices.Create(contract, [otherParty], "MSG-OC-27",
                $"delivery-dispute:{id}:party:{now.Ticks}", now, $"DSP-{id}. {note}"))
                repository.AddNotification(notice);
            repository.AddAudit(Audit(contract.B2bcontractId, MessageAction,
                new { Input = new { TicketId = id, Files = evidence.Count } }, note, now));
            await unitOfWork.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return FeatureResult<object>.Ok(new { message = OfftakeWorkflowMessages.EvidenceReceived });
        }
        catch (DbUpdateConcurrencyException)
        {
            return Fail("CONFLICT", OfftakeDisputeMessages.Stale);
        }
        catch (DbUpdateException)
        {
            return Fail("SAVE_FAILED", OfftakeDisputeMessages.SaveFailed);
        }
    }

    internal static DateTime? PartyReplyDeadline(DisputeTicket ticket) =>
        OfftakeContractRules.OpenDispute(ticket) ? (ticket.LastPartyReplyAt ?? ticket.CreatedAt).Add(ReplyWindow) : null;

    internal static string? WaitingParty(DisputeTicket ticket, long farmerUserId) =>
        !OfftakeContractRules.OpenDispute(ticket) ? null
            : (ticket.LastPartyReplyByUserId ?? ticket.SubmittedByUserId) == farmerUserId
                ? "WholesaleBuyer" : "Farmer";

    internal static string PartyDisplayStatus(DisputeTicket ticket, DateTime now)
    {
        if (!OfftakeContractRules.OpenDispute(ticket))
            return "Agreed";
        if (IsReviewable(ticket))
            return "UnderReview";
        if (PartyReplyDeadline(ticket) <= now)
            return "Unresolved";
        return ticket.LastPartyReplyAt.HasValue ? "Discussing" : "Waiting";
    }

    internal static bool IsReviewable(DisputeTicket ticket) =>
        ticket.TicketStatus is "UnderReview" or DisputeTicket.StatusWaitingInfo;

    internal static string DisplayStatus(string ticketStatus, bool waiting) => ticketStatus switch
    {
        "UnderReview" or DisputeTicket.StatusWaitingInfo => waiting ? "WaitingEvidence" : "UnderReview",
        "Resolved" or "Closed" or "Rejected" => "Resolved",
        _ => ticketStatus,
    };

    /// <summary>
    /// Buyer-facing status of a DSP case: Resolved; Open (Farmer has not answered yet); Discussing; or Unresolved
    /// when the party that owes a reply let 48 hours pass. Also returns that party and the reminder deadline.
    /// </summary>
    public static (string Status, DateTime? DueAt, string? AwaitingParty) Describe(
        DisputeTicket ticket, long farmerUserId, IEnumerable<DateTime> farmerReplies,
        IEnumerable<(bool FromBuyer, DateTime At)> messages, DateTime now)
    {
        if (!OfftakeContractRules.OpenDispute(ticket))
            return ("Resolved", null, null);
        var farmerAt = farmerReplies
            .Concat(ticket.DisputeEvidences.Where(e => e.SubmittedByUserId == farmerUserId).Select(e => e.SubmittedAt))
            .Concat(messages.Where(m => !m.FromBuyer).Select(m => m.At))
            .Select(Utc).DefaultIfEmpty(DateTime.MinValue).Max();
        var buyerAt = ticket.DisputeEvidences.Where(e => e.SubmittedByUserId != farmerUserId)
            .Select(e => e.SubmittedAt).Concat(messages.Where(m => m.FromBuyer).Select(m => m.At))
            .Select(Utc).Append(Utc(ticket.CreatedAt)).Max();
        var farmerOwes = farmerAt < buyerAt;
        var due = (farmerOwes ? buyerAt : farmerAt).Add(ReplyWindow);
        var status = due <= now ? "Unresolved" : farmerAt == DateTime.MinValue ? "Open" : "Discussing";
        return (status, due, farmerOwes ? "Farmer" : "WholesaleBuyer");
    }

    private AuditLog Audit(long contractId, string action, object value, string? reason, DateTime now) => new()
    {
        PerformedByUserId = actor.UserId,
        EntityType = "FarmerOfftakeContract",
        EntityId = contractId,
        Action = action,
        NewValue = JsonSerializer.Serialize(value),
        Reason = reason,
        OccurredAt = now,
    };

    private static DateTime Utc(DateTime value) => DateTime.SpecifyKind(value, DateTimeKind.Utc);

    private static FeatureResult<object> Fail(string code, string message) => FeatureResult<object>.Fail(code, message);

    private static FeatureResult<object> Field(string field, string message) =>
        new(null, new FeatureError("INVALID", message, new Dictionary<string, string[]> { [field] = [message] }));
}
