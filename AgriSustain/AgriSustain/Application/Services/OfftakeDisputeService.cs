using System.Text.Json;
using AgriSustain.Application.Common;
using AgriSustain.Application.DTOs.Offtake;
using AgriSustain.Application.Interfaces;
using AgriSustain.Domain.Entities;
using AgriSustain.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;

namespace AgriSustain.Application.Services;

public sealed class OfftakeDisputeService(
    OfftakeDisputeRepository repository,
    IOfftakeRepository contracts,
    IUseCaseUnitOfWork unitOfWork,
    ICurrentActor actor,
    IFarmerComplaintFiles files,
    TimeProvider clock)
{
    public const string MessageAction = "DeliveryDisputeMessage";
    public static readonly TimeSpan ReplyWindow = TimeSpan.FromHours(48);
    public static readonly TimeSpan SupportDecisionSla = TimeSpan.FromHours(72);

    public async Task<FeatureResult<object>> ReferAsync(OfftakeDisputeReferral input, CancellationToken ct)
    {
        var note = input.Note?.Trim();
        if (note is not { Length: >= 1 and <= 500 }) return Field("note", OfftakeDisputeMessages.ReferralNote);
        var references = input.Evidence ?? [];
        var existing = input.ExistingEvidenceIds ?? [];
        if (references.Count + existing.Count is < 1 or > 5 || existing.Distinct().Count() != existing.Count
            || !await FileReferencesValid(references, ct))
            return Field("evidence", OfftakeDisputeMessages.ReferralEvidence);

        try
        {
            await using var tx = await unitOfWork.BeginAsync(ct);
            if (!await repository.LockContractAsync(input.ContractId, ct)
                || await repository.ContractAsync(input.ContractId, ct) is not { } contract
                || !IsParty(contract))
                return Fail("NOT_FOUND", OfftakeDisputeMessages.NotFound);
            var shipment = await contracts.FindShipmentForInspectionAsync(contract.WholesaleBuyerProfileId,
                input.ContractId, input.ShipmentId, ct);
            if (shipment?.ShippedAt is null || shipment.ContractMilestone is not { } milestone
                || contract.Status is not ("Active" or "Terminated"))
                return Fail("CONFLICT", OfftakeDisputeMessages.Stale);

            var order = shipment.SellerOrder;
            var tickets = order.DisputeTickets.Where(t => t.DisputeReason == OfftakeDisputeRepository.Reason).ToList();
            var ticket = tickets.SingleOrDefault(t => t.ShipmentId == input.ShipmentId);
            var unlinked = tickets.Where(t => t.ShipmentId == null).ToList();
            if (ticket is null && unlinked.Count > 0)
            {
                if (unlinked.Count != 1 || await repository.SingleShipmentAsync(order.SellerOrderId, ct) != shipment.ShipmentId)
                    return Fail("CONFLICT", OfftakeDisputeMessages.ReconcileFirst);
                ticket = unlinked[0];
            }
            if (ticket is not null && !OfftakeContractRules.OpenDispute(ticket))
                return Fail("CONFLICT", OfftakeDisputeMessages.Closed);
            if (ticket?.SupportReferredAt.HasValue == true)
                return FeatureResult<object>.Ok(new { id = ticket.DisputeTicketId, message = OfftakeDisputeMessages.Referred });
            if (shipment.ShipmentItems.Count == 0 || shipment.ShipmentItems.All(i => i.ReconciliationStatus is "Accepted" or "Resolved")
                || milestone.Invoices.Any(i => i.InvoiceStatus != "Cancelled" && i.InvoiceLines.Any(l =>
                    l.ShipmentItemId is long lineId && shipment.ShipmentItems.Any(s => s.ShipmentItemId == lineId))))
                return Fail("CONFLICT", OfftakeDisputeMessages.ReconcileFirst);
            var reused = ticket?.DisputeEvidences.Where(e => e.SubmittedByUserId == actor.UserId
                && existing.Contains(e.DisputeEvidenceId) && !string.IsNullOrWhiteSpace(e.FileUrl)).ToList() ?? [];
            if (reused.Count != existing.Count
                || reused.Any(e => !string.IsNullOrWhiteSpace(e.FileUrl) && references.Contains(e.FileUrl)))
                return Field("evidence", OfftakeDisputeMessages.ReferralEvidence);

            var now = clock.GetUtcNow().UtcDateTime;
            if (ticket is null)
            {
                if (OfftakeContractRules.CanInspect(shipment))
                {
                    if (actor.UserId != contract.FarmerProfile.UserId)
                        return Fail("CONFLICT", OfftakeDisputeMessages.BuyerMustInspectFirst);
                    if (OfftakeContractRules.InspectionDeadline(shipment.ShippedAt.Value) > now)
                        return Fail("CONFLICT", OfftakeDisputeMessages.UninspectedTooEarly);
                }
                ticket = new DisputeTicket
                {
                    B2bcontractId = contract.B2bcontractId, SubmittedByUserId = actor.UserId,
                    CreatedAt = now, DisputeReason = OfftakeDisputeRepository.Reason, Description = note,
                };
                order.DisputeTickets.Add(ticket);
            }
            ticket.ShipmentId = shipment.ShipmentId;
            ticket.SupportReferredAt = now;
            ticket.SupportReferredByUserId = actor.UserId;
            ticket.TicketStatus = DisputeTicket.StatusOpen;
            var uploaded = Attach(ticket, references, note, now, null);
            await unitOfWork.SaveChangesAsync(ct);

            var id = ticket.DisputeTicketId;
            repository.AddAudit(Audit(contract.B2bcontractId, OfftakeDisputeConversation.ReferralAction,
                new(id, references.Count + reused.Count, note, null,
                    uploaded.Select(e => e.DisputeEvidenceId).Concat(existing).ToArray()), now));
            var recipients = (await repository.ReviewersAsync(ct)).Append(OtherParty(contract));
            foreach (var notice in OfftakeContractNotices.Create(contract, recipients, "MSG158",
                $"delivery-dsp:{id}:refer", now, $"DSP-{id}. {note}"))
                repository.AddNotification(notice);
            await unitOfWork.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return FeatureResult<object>.Ok(new { id, message = OfftakeDisputeMessages.Referred });
        }
        catch (DbUpdateException)
        {
            return Fail("CONFLICT", OfftakeDisputeMessages.Stale);
        }
    }

    public async Task<FeatureResult<object>> SubmitPartyEvidenceAsync(
        long id, OfftakeDisputePartyEvidenceInput input, CancellationToken ct)
    {
        var note = input.Note?.Trim();
        if (note is not { Length: >= 1 and <= 500 })
            return Field("note", OfftakeDisputeMessages.PartyNote);
        var references = input.Evidence ?? [];
        if (!await FileReferencesValid(references, ct))
            return Field("evidence", OfftakeDisputeMessages.PartyFiles);

        try
        {
            await using var tx = await unitOfWork.BeginAsync(ct);
            if (!await repository.LockAsync(id, ct)
                || await repository.FindAsync(id, tracked: true, ct) is not { B2bcontract: { } contract } ticket
                || !IsParty(contract))
                return Fail("NOT_FOUND", OfftakeDisputeMessages.NotFound);
            if (!OfftakeContractRules.OpenDispute(ticket))
                return Fail("CONFLICT", OfftakeDisputeMessages.Closed);
            var now = clock.GetUtcNow().UtcDateTime;
            var open = PendingEvidence(ticket, now).FirstOrDefault(request =>
                request.RequestedPartyUserId == actor.UserId
                && (!input.RequestId.HasValue || request.EvidenceRequestId == input.RequestId));
            if (input.RequestId.HasValue && open is null)
                return Fail("CONFLICT", OfftakeDisputeMessages.RequestUnavailable);
            if (open is not null && references.Count == 0)
                return Field("evidence", OfftakeDisputeMessages.SupplementRequired);

            var uploaded = Attach(ticket, references, note, now, open);
            open?.MarkAnswered(now);
            if (ticket.SupportReferredAt.HasValue && ticket.SupportReferredByUserId != actor.UserId)
                ticket.SupportResponseAt ??= now;
            if (ticket.TicketStatus == DisputeTicket.StatusWaitingInfo && !PendingEvidence(ticket, now).Any())
                ticket.TicketStatus = DisputeTicket.StatusUnderReview;
            ticket.LastPartyReplyAt = now;
            ticket.LastPartyReplyByUserId = actor.UserId;
            await unitOfWork.SaveChangesAsync(ct);

            repository.AddAudit(Audit(contract.B2bcontractId, MessageAction,
                new(id, references.Count, note, null, uploaded.Select(e => e.DisputeEvidenceId).ToArray()), now));
            foreach (var notice in OfftakeContractNotices.Create(contract, [OtherParty(contract)], "MSG-OC-27",
                $"delivery-dsp:{id}:reply:{now.Ticks}", now, $"DSP-{id}. {note}"))
                repository.AddNotification(notice);
            if (ticket.SupportReferredAt.HasValue)
            {
                var reviewers = ticket.AssignedStaffUserId is long staff ? [staff] : await repository.ReviewersAsync(ct);
                foreach (var notice in OfftakeContractNotices.Create(contract, reviewers, "MSG-OC-18",
                    $"delivery-dsp:{id}:support-reply:{now.Ticks}", now, $"DSP-{id}. {note}"))
                    repository.AddNotification(notice);
            }
            await unitOfWork.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return FeatureResult<object>.Ok(new { message = OfftakeWorkflowMessages.EvidenceReceived });
        }
        catch (DbUpdateException)
        {
            return Fail("CONFLICT", OfftakeDisputeMessages.Stale);
        }
    }

    private bool IsParty(B2bcontract contract) => contract.FarmerProfile.UserId == actor.UserId
        || contract.WholesaleBuyerProfile.UserId == actor.UserId;

    private long OtherParty(B2bcontract contract) => contract.FarmerProfile.UserId == actor.UserId
        ? contract.WholesaleBuyerProfile.UserId : contract.FarmerProfile.UserId;

    private async Task<bool> FileReferencesValid(IReadOnlyList<string> evidence, CancellationToken ct)
    {
        if (evidence.Count > 5 || evidence.Distinct().Count() != evidence.Count) return false;
        foreach (var url in evidence)
            if (string.IsNullOrWhiteSpace(url) || !await files.IsValidOwnedAsync(actor.UserId, url, ct)) return false;
        return true;
    }

    private List<DisputeEvidence> Attach(DisputeTicket ticket, IReadOnlyList<string> references,
        string note, DateTime now, DisputeEvidenceRequest? request)
    {
        var uploads = references.Select(url => new DisputeEvidence
        {
            SubmittedByUserId = actor.UserId, FileUrl = url, Description = note, SubmittedAt = now,
            EvidenceRequest = request,
        }).ToList();
        foreach (var item in uploads) ticket.DisputeEvidences.Add(item);
        return uploads;
    }

    private AuditLog Audit(long contractId, string action, DisputeEntryAudit value, DateTime now) => new()
    {
        PerformedByUserId = actor.UserId, EntityType = "FarmerOfftakeContract", EntityId = contractId,
        Action = action, NewValue = JsonSerializer.Serialize(new { Input = value }),
        Reason = value.Note is { } note ? note[..Math.Min(note.Length, 500)] : null, OccurredAt = now,
    };

    internal static IEnumerable<DisputeEvidenceRequest> PendingEvidence(DisputeTicket ticket, DateTime now) =>
        ticket.DisputeEvidenceRequests.Where(r => r.IsOpenFor(r.RequestedPartyUserId)
            && (r.DueAt ?? r.RequestedAt.Add(ReplyWindow)) > now);

    internal static bool InitialResponsePending(DisputeTicket ticket, DateTime now) =>
        ticket.SupportReferredAt is DateTime at && ticket.SupportResponseAt == null && at.Add(ReplyWindow) > now;

    internal static bool BilateralResponseExpired(DisputeTicket ticket, DateTime now) =>
        OfftakeContractRules.OpenDispute(ticket)
        && !ticket.SupportReferredAt.HasValue
        && DateTime.SpecifyKind(ticket.LastPartyReplyAt ?? ticket.CreatedAt, DateTimeKind.Utc).Add(ReplyWindow) <= now;

    internal static DateTime? DecisionReadyAt(DisputeTicket ticket, DateTime now)
    {
        if (!OfftakeContractRules.OpenDispute(ticket) || ticket.SupportReferredAt is not DateTime referredRaw)
            return null;
        if (InitialResponsePending(ticket, now) || PendingEvidence(ticket, now).Any())
            return null;
        var referredAt = DateTime.SpecifyKind(referredRaw, DateTimeKind.Utc);
        var initialDeadline = referredAt.Add(ReplyWindow);
        var ready = ticket.SupportResponseAt is DateTime respondedRaw
            && DateTime.SpecifyKind(respondedRaw, DateTimeKind.Utc) < initialDeadline
            ? DateTime.SpecifyKind(respondedRaw, DateTimeKind.Utc)
            : initialDeadline;
        foreach (var req in ticket.DisputeEvidenceRequests)
        {
            var due = DateTime.SpecifyKind(req.DueAt ?? req.RequestedAt.Add(ReplyWindow), DateTimeKind.Utc);
            var resolved = req.RespondedAt is DateTime answeredRaw
                && DateTime.SpecifyKind(answeredRaw, DateTimeKind.Utc) < due
                ? DateTime.SpecifyKind(answeredRaw, DateTimeKind.Utc)
                : due;
            if (resolved > ready) ready = resolved;
        }
        return ready;
    }

    internal static DateTime? DecisionSlaDueAt(DisputeTicket ticket, DateTime now) =>
        DecisionReadyAt(ticket, now) is DateTime ready ? ready.Add(SupportDecisionSla) : null;

    internal static bool IsDecisionSlaOverdue(DisputeTicket ticket, DateTime now) =>
        DecisionSlaDueAt(ticket, now) is DateTime due && due <= now;

    internal static DateTime? PartyReplyDeadline(DisputeTicket ticket, DateTime now)
    {
        if (!OfftakeContractRules.OpenDispute(ticket)) return null;
        if (ticket.SupportReferredAt.HasValue)
        {
            var requests = PendingEvidence(ticket, now).Select(r => r.DueAt ?? r.RequestedAt.Add(ReplyWindow)).ToList();
            if (InitialResponsePending(ticket, now)) requests.Add(ticket.SupportReferredAt.Value.Add(ReplyWindow));
            return requests.Count == 0 ? null : requests.Min();
        }
        return (ticket.LastPartyReplyAt ?? ticket.CreatedAt).Add(ReplyWindow);
    }

    internal static string? WaitingParty(DisputeTicket ticket, long farmerId, DateTime now)
    {
        if (!OfftakeContractRules.OpenDispute(ticket)) return null;
        if (ticket.SupportReferredAt.HasValue)
        {
            var parties = PendingEvidence(ticket, now).Select(r => r.RequestedPartyUserId).Distinct().ToList();
            if (parties.Count > 1) return "Both";
            if (parties.Count == 1) return parties[0] == farmerId ? "Farmer" : "WholesaleBuyer";
            return InitialResponsePending(ticket, now)
                ? ticket.SupportReferredByUserId == farmerId ? "WholesaleBuyer" : "Farmer" : null;
        }
        return (ticket.LastPartyReplyByUserId ?? ticket.SubmittedByUserId) == farmerId ? "WholesaleBuyer" : "Farmer";
    }

    internal static string PartyDisplayStatus(DisputeTicket ticket, DateTime now)
    {
        if (!OfftakeContractRules.OpenDispute(ticket))
            return !ticket.SupportReferredAt.HasValue && ticket.TicketStatus == "Resolved"
                && ticket.AssignedStaffUserId == null ? "Agreed" : "Resolved";
        if (ticket.SupportReferredAt is null) return "Discussing";
        if (ticket.TicketStatus == DisputeTicket.StatusOpen) return "PendingReview";
        return PendingEvidence(ticket, now).Any() ? "WaitingEvidence" : "UnderReview";
    }

    private static FeatureResult<object> Fail(string code, string message) => FeatureResult<object>.Fail(code, message);
    private static FeatureResult<object> Field(string field, string message) =>
        new(null, new FeatureError("INVALID", message, new Dictionary<string, string[]> { [field] = [message] }));
}
