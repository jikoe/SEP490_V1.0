using System.Text.Json;
using AgriSustain.Application.DTOs.Offtake;
using AgriSustain.Domain.Entities;

namespace AgriSustain.Application.Services;

internal static class OfftakeDisputeConversation
{
    internal const string ReferralAction = "OfftakeDeliveryReferral";
    internal const string DecisionAction = "OfftakeDeliveryDecision";

    internal static string RequestStatus(DisputeEvidenceRequest request, DateTime now) =>
        request.RespondedAt.HasValue ? "Answered"
        : request.RequestStatus == DisputeTicket.EvidenceRequestExpired ? "Expired"
        : !request.IsOpenFor(request.RequestedPartyUserId) ? "Closed"
        : request.ResponseDeadline <= now ? "Expired" : "Pending";

    internal static T? Input<T>(AuditLog log)
    {
        if (log.NewValue is null) return default;
        try
        {
            using var json = JsonDocument.Parse(log.NewValue);
            return json.RootElement.TryGetProperty("Input", out var input) ? input.Deserialize<T>() : default;
        }
        catch (JsonException)
        {
            return default;
        }
    }

    internal static IReadOnlyList<OfftakeConversationEntry> Entries(IEnumerable<AuditLog> history,
        DisputeTicket ticket, long farmerId, long buyerId)
    {
        var messages = new List<OfftakeConversationEntry>();
        foreach (var log in history.OrderBy(a => a.OccurredAt).ThenBy(a => a.AuditLogId))
        {
            if (log.PerformedByUserId != farmerId && log.PerformedByUserId != buyerId) continue;
            string party = log.PerformedByUserId == farmerId ? "Farmer" : "WholesaleBuyer";
            DateTime at = DateTime.SpecifyKind(log.OccurredAt, DateTimeKind.Utc);
            if ((log.Action is OfftakeDisputeService.MessageAction or ReferralAction)
                && Input<DisputeEntryAudit>(log) is { } entry && entry.TicketId == ticket.DisputeTicketId)
            {
                messages.Add(new(party, at, entry.Note ?? log.Reason, entry.Quantity,
                    entry.EvidenceIds ?? [], entry.Files, log.Action == ReferralAction ? "Referral" : "Message"));
            }
            else if (log.Action == "Discrepancy"
                && Input<ContractDiscrepancyResponseRequest>(log) is { } reply && reply.TicketId == ticket.DisputeTicketId)
            {
                messages.Add(new(party, at, reply.Reason ?? log.Reason, reply.ProposedQuantity,
                    ticket.DisputeEvidences.Where(e => reply.Evidence.Contains(e.FileUrl ?? "")
                        && e.SubmittedByUserId == farmerId).Select(e => e.DisputeEvidenceId).ToArray(),
                    reply.Evidence.Count, "Message"));
            }
        }
        if (!string.IsNullOrWhiteSpace(ticket.Description)
            && !messages.Any(m => m.Kind == "Referral" && m.Note == ticket.Description
                && m.At == DateTime.SpecifyKind(ticket.CreatedAt, DateTimeKind.Utc)))
        {
            var ids = ticket.DisputeEvidences.Where(e => e.SubmittedByUserId == ticket.SubmittedByUserId
                && e.Description == ticket.Description && !string.IsNullOrWhiteSpace(e.FileUrl))
                .Select(e => e.DisputeEvidenceId).ToArray();
            var party = ticket.SubmittedByUserId == farmerId ? "Farmer" : "WholesaleBuyer";
            messages.Insert(0, new(party, DateTime.SpecifyKind(ticket.CreatedAt, DateTimeKind.Utc),
                ticket.Description, null, ids, ids.Length, "Opening"));
        }
        return messages;
    }

    internal static OfftakeDisputeDecision? Decision(IEnumerable<AuditLog> history, DisputeTicket ticket)
    {
        if (OfftakeContractRules.OpenDispute(ticket)) return null;
        foreach (var log in history.Where(log => log.Action == DecisionAction)
                     .OrderByDescending(log => log.OccurredAt).ThenByDescending(log => log.AuditLogId))
        {
            if (Input<OfftakeDeliveryDecisionAudit>(log) is { } decision
                && decision.TicketId == ticket.DisputeTicketId)
                return new(decision.Finding, log.Reason ?? ticket.ResolutionNotes,
                    DateTime.SpecifyKind(log.OccurredAt, DateTimeKind.Utc), decision.Lots);
        }

        if (!ticket.SupportReferredAt.HasValue && !ticket.DecisionAt.HasValue) return null;
        DateTime? resolvedAt = ticket.DecisionAt ?? ticket.ResolvedAt;
        return new(ticket.FaultParty, ticket.ResolutionNotes,
            resolvedAt is { } at ? DateTime.SpecifyKind(at, DateTimeKind.Utc) : null, []);
    }
}
