using System.Globalization;
using System.Text.Json;
using AgriSustain.Application.Common;
using AgriSustain.Application.DTOs.Offtake;
using AgriSustain.Application.Interfaces;
using AgriSustain.Domain.Entities;
using AgriSustain.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;

namespace AgriSustain.Application.Services;

/// <summary>
/// UC-CS-03 Resolve Offtake Delivery Dispute. Customer Support reviews one shared ticket per delivery,
/// requests evidence from either party, then records the party at fault and the final accepted quantity
/// of every disputed lot. Acceptance and invoicing of the affected delivery resume only after the decision.
/// A fault finding never creates a refund on its own (BR-OC-05).
/// </summary>
public sealed class OfftakeDisputeService(
    OfftakeDisputeRepository repository,
    IUseCaseUnitOfWork unitOfWork,
    ICurrentActor actor,
    IFarmerComplaintFiles files,
    TimeProvider clock)
{
    public const string AuditAction = "DeliveryDisputeDecision";
    public static readonly TimeSpan FirstResponseWindow = TimeSpan.FromHours(48);
    internal static readonly TimeSpan EvidenceWindow = TimeSpan.FromHours(48);
    private const int PageSize = 10;
    private static readonly CultureInfo Vietnam = CultureInfo.GetCultureInfo("vi-VN");

    public async Task<FeatureResult<object>> ListAsync(OfftakeDisputeQuery input, CancellationToken ct)
    {
        if (!await repository.CanReviewAsync(actor.UserId, ct))
            return Fail("FORBIDDEN", OfftakeDisputeMessages.Forbidden);

        var now = clock.GetUtcNow().UtcDateTime;
        var query = repository.Tickets().AsNoTracking();
        var keyword = input.Keyword?.Trim();
        if (!string.IsNullOrEmpty(keyword))
        {
            var code = keyword.StartsWith("DSP-", StringComparison.OrdinalIgnoreCase) ? keyword[4..] : keyword.TrimStart('#');
            var id = long.TryParse(code, out var parsed) ? parsed : 0;
            query = query.Where(t => t.DisputeTicketId == id || t.B2bcontract!.ContractNumber.Contains(keyword));
        }

        var waiting = query.Where(t => t.DisputeEvidenceRequests.Any(r => r.RequestStatus == DisputeTicket.EvidenceRequestPending
            && r.RespondedAt == null && r.DueAt > now
            && !t.DisputeEvidences.Any(e => e.SubmittedByUserId == r.RequestedPartyUserId && e.SubmittedAt > r.RequestedAt)))
            .Select(t => t.DisputeTicketId);
        query = input.Status switch
        {
            "UnderReview" => query.Where(t => (t.TicketStatus == "UnderReview" || t.TicketStatus == DisputeTicket.StatusWaitingInfo)
                && !waiting.Contains(t.DisputeTicketId)),
            "WaitingEvidence" => query.Where(t => (t.TicketStatus == "UnderReview" || t.TicketStatus == DisputeTicket.StatusWaitingInfo)
                && waiting.Contains(t.DisputeTicketId)),
            "Open" => query.Where(t => t.TicketStatus == "Open"),
            "Resolved" => query.Where(t => t.TicketStatus == "Resolved" || t.TicketStatus == "Closed" || t.TicketStatus == "Rejected"),
            _ => query,
        };

        var total = await query.CountAsync(ct);
        var page = Math.Clamp(input.Page, 1, Math.Max(1, (int)Math.Ceiling(total / (double)PageSize)));
        var rows = await query.OrderBy(t => t.TicketStatus == "Resolved" || t.TicketStatus == "Closed" || t.TicketStatus == "Rejected")
            .ThenBy(t => t.CreatedAt).ThenBy(t => t.DisputeTicketId)
            .Skip((page - 1) * PageSize).Take(PageSize)
            .Select(t => new
            {
                id = t.DisputeTicketId,
                code = "DSP-" + t.DisputeTicketId,
                contractNumber = t.B2bcontract!.ContractNumber,
                sellerOrderCode = t.SellerOrder == null ? null : t.SellerOrder.SellerOrderCode,
                farmer = t.B2bcontract.FarmerProfile.FarmName,
                buyer = t.B2bcontract.WholesaleBuyerProfile.CompanyName,
                requester = t.SubmittedByUser.FullName,
                t.TicketStatus,
                waiting = waiting.Contains(t.DisputeTicketId),
                t.CreatedAt,
            }).ToListAsync(ct);
        var items = rows.Select(r => new
        {
            r.id, r.code, r.contractNumber, r.sellerOrderCode, r.farmer, r.buyer, r.requester,
            status = DisplayStatus(r.TicketStatus, r.waiting),
            createdAt = Utc(r.CreatedAt),
        });
        return FeatureResult<object>.Ok(new { items, total, page, pageSize = PageSize });
    }

    public async Task<FeatureResult<object>> DetailAsync(long id, CancellationToken ct)
    {
        if (!await repository.CanReviewAsync(actor.UserId, ct))
            return Fail("FORBIDDEN", OfftakeDisputeMessages.Forbidden);
        var ticket = await repository.FindAsync(id, tracked: false, ct);
        if (ticket?.B2bcontract is null)
            return Fail("NOT_FOUND", OfftakeDisputeMessages.NotFound);

        var now = clock.GetUtcNow().UtcDateTime;
        var contract = ticket.B2bcontract;
        long farmerUser = contract.FarmerProfile.UserId, buyerUser = contract.WholesaleBuyerProfile.UserId;
        var requests = DescribeRequests(ticket, farmerUser, now);
        var waiting = IsReviewable(ticket) && requests.Any(r => r.Status == "Pending");
        var lots = Lots(ticket);
        var replies = await RepliesAsync(contract.B2bcontractId, id, ct);
        var names = await repository.NamesAsync(ticket.DisputeEvidences.Select(e => e.SubmittedByUserId)
            .Append(ticket.AssignedStaffUserId ?? 0), ct);
        var first = FirstResponse(ticket, farmerUser, buyerUser);
        return FeatureResult<object>.Ok(new
        {
            id,
            code = "DSP-" + id,
            contractNumber = contract.ContractNumber,
            contractStatus = contract.Status,
            sellerOrderCode = ticket.SellerOrder?.SellerOrderCode,
            status = DisplayStatus(ticket.TicketStatus, waiting),
            farmer = contract.FarmerProfile.FarmName,
            buyer = contract.WholesaleBuyerProfile.CompanyName,
            requester = ticket.SubmittedByUser.FullName,
            requesterParty = Party(ticket.SubmittedByUserId, farmerUser),
            description = ticket.Description,
            escalationNote = ticket.DecisionAt == null ? ticket.ResolutionNotes : null,
            createdAt = Utc(ticket.CreatedAt),
            firstResponse = first is null ? null : new
            {
                party = first.Value.Party,
                dueAt = first.Value.DueAt,
                answered = first.Value.Answered,
                overdue = !first.Value.Answered && first.Value.DueAt < now,
            },
            lots = lots.Select(l => new
            {
                id = l.Item.ShipmentItemId,
                shipmentId = l.Item.ShipmentId,
                product = l.Item.OrderItemBatchAllocation.OrderItem.ProductNameSnapshot,
                shipped = l.Item.ShippedQuantity,
                received = l.Item.ReceivedQuantity,
                accepted = l.Item.AcceptedQuantity,
                grade = l.Item.QualityResult,
                status = l.Item.ReconciliationStatus,
                farmerProposal = replies.FirstOrDefault(r => r.ShipmentItemId == l.Item.ShipmentItemId)?.Quantity,
                farmerResolution = replies.FirstOrDefault(r => r.ShipmentItemId == l.Item.ShipmentItemId)?.Resolution,
            }),
            evidence = ticket.DisputeEvidences.OrderBy(e => e.SubmittedAt).Select(e => new
            {
                id = e.DisputeEvidenceId,
                party = Party(e.SubmittedByUserId, farmerUser, buyerUser),
                submittedBy = names.GetValueOrDefault(e.SubmittedByUserId),
                description = e.Description,
                submittedAt = Utc(e.SubmittedAt),
                requestId = e.EvidenceRequestId,
                hasFile = !string.IsNullOrEmpty(e.FileUrl),
            }),
            evidenceRequests = requests,
            canRequestEvidence = IsReviewable(ticket),
            canDecide = IsReviewable(ticket) && !waiting && lots.Count > 0,
            pendingInspection = IsReviewable(ticket) && lots.Count == 0,
            decision = ticket.DecisionAt is null ? null : new
            {
                faultParty = ticket.FaultParty,
                reason = ticket.ResolutionNotes,
                decidedAt = Utc(ticket.DecisionAt.Value),
                reviewer = names.GetValueOrDefault(ticket.AssignedStaffUserId ?? 0),
            },
        });
    }

    public async Task<FeatureResult<object>> RequestEvidenceAsync(
        long id, OfftakeDisputeEvidenceRequestInput input, CancellationToken ct)
    {
        if (!await repository.CanReviewAsync(actor.UserId, ct))
            return Fail("FORBIDDEN", OfftakeDisputeMessages.Forbidden);
        var now = clock.GetUtcNow().UtcDateTime;
        var note = input.Note?.Trim();
        if (input.Party is not ("Farmer" or "WholesaleBuyer" or "Both"))
            return Field(nameof(input.Party), OfftakeDisputeMessages.PartyRequired);
        if (note is not { Length: >= 10 and <= 1000 })
            return Field(nameof(input.Note), OfftakeDisputeMessages.NoteRequired);
        // DueAt is a persisted computed column (RequestedAt + 48h), so every request gets the same window.
        var due = now.Add(EvidenceWindow);

        try
        {
            await using var tx = await unitOfWork.BeginAsync(ct);
            if (!await repository.LockAsync(id, ct))
                return Fail("NOT_FOUND", OfftakeDisputeMessages.NotFound);
            var ticket = await repository.FindAsync(id, tracked: true, ct);
            if (ticket?.B2bcontract is null)
                return Fail("NOT_FOUND", OfftakeDisputeMessages.NotFound);
            if (!IsReviewable(ticket))
                return Fail("CONFLICT", OfftakeDisputeMessages.Stale);

            var contract = ticket.B2bcontract;
            long farmerUser = contract.FarmerProfile.UserId, buyerUser = contract.WholesaleBuyerProfile.UserId;
            var parties = input.Party switch
            {
                "Farmer" => new[] { farmerUser },
                "WholesaleBuyer" => [buyerUser],
                _ => [farmerUser, buyerUser],
            };
            if (parties.Any(p => IsWaitingFor(ticket, p, now)))
                return Fail("CONFLICT", OfftakeDisputeMessages.AlreadyRequested);

            foreach (var party in parties)
            {
                ticket.DisputeEvidenceRequests.Add(new DisputeEvidenceRequest
                {
                    RequestedPartyUserId = party,
                    RequestedByUserId = actor.UserId,
                    RequestedAt = now,
                    RequestStatus = DisputeTicket.EvidenceRequestPending,
                    Instructions = note,
                });
            }
            ticket.AssignedStaffUserId = actor.UserId;
            if (ticket.TicketStatus == DisputeTicket.StatusWaitingInfo)
                ticket.TicketStatus = DisputeTicket.StatusUnderReview;

            foreach (var notice in OfftakeContractNotices.Create(contract, parties, "MSG-OC-17",
                         $"delivery-dispute:{id}:evidence:{now.Ticks}", now,
                         $"Hồ sơ DSP-{id}: {note} Hạn phản hồi: {Local(due)}."))
            {
                repository.AddNotification(notice);
            }
            repository.AddAudit(Audit(contract.B2bcontractId, "DeliveryDisputeEvidenceRequest",
                new { ticketId = id, input.Party, due }, note, now));
            await unitOfWork.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return FeatureResult<object>.Ok(new { message = OfftakeWorkflowMessages.EvidenceRequested });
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

    public async Task<FeatureResult<object>> DecideAsync(long id, OfftakeDisputeDecisionInput input, CancellationToken ct)
    {
        if (!await repository.CanReviewAsync(actor.UserId, ct))
            return Fail("FORBIDDEN", OfftakeDisputeMessages.Forbidden);
        var reason = input.Reason?.Trim();
        if (input.FaultParty is not ("Farmer" or "WholesaleBuyer" or "None"))
            return Field(nameof(input.FaultParty), OfftakeDisputeMessages.FaultRequired);
        if (reason is not { Length: >= 20 and <= 1000 })
            return Field(nameof(input.Reason), OfftakeDisputeMessages.ReasonRequired);
        if (input.Items is not { Count: > 0 } || input.Items.Any(x => x is null || x.Accepted < 0
                || decimal.Round(x.Accepted, 3) != x.Accepted)
            || input.Items.Select(x => x.ItemId).Distinct().Count() != input.Items.Count)
            return Field(nameof(input.Items), OfftakeDisputeMessages.Quantities);

        try
        {
            await using var tx = await unitOfWork.BeginAsync(ct);
            if (!await repository.LockAsync(id, ct))
                return Fail("NOT_FOUND", OfftakeDisputeMessages.NotFound);
            var ticket = await repository.FindAsync(id, tracked: true, ct);
            if (ticket?.B2bcontract is null)
                return Fail("NOT_FOUND", OfftakeDisputeMessages.NotFound);
            var now = clock.GetUtcNow().UtcDateTime;
            var contract = ticket.B2bcontract;
            long farmerUser = contract.FarmerProfile.UserId, buyerUser = contract.WholesaleBuyerProfile.UserId;
            // A repeated decision keeps the first result (proposal section 6, test 1).
            if (!IsReviewable(ticket))
                return Fail("CONFLICT", OfftakeDisputeMessages.Stale);
            if (DescribeRequests(ticket, farmerUser, now).Any(r => r.Status == "Pending"))
                return Fail("CONFLICT", OfftakeDisputeMessages.WaitingEvidence);

            var lots = Lots(ticket);
            if (lots.Count == 0)
                return Fail("CONFLICT", OfftakeDisputeMessages.NotInspected);
            var byItem = input.Items.ToDictionary(x => x.ItemId);
            if (lots.Count != byItem.Count || lots.Any(l => !byItem.TryGetValue(l.Item.ShipmentItemId, out var line)
                    || l.Item.ReceivedQuantity is not decimal received || line.Accepted > received))
                return Field(nameof(input.Items), OfftakeDisputeMessages.Quantities);

            var before = lots.Select(l => new { l.Item.ShipmentItemId, l.Item.AcceptedQuantity, l.Item.ReconciliationStatus }).ToList();
            foreach (var lot in lots)
            {
                lot.Item.AcceptedQuantity = byItem[lot.Item.ShipmentItemId].Accepted;
                lot.Item.ReconciliationStatus = "Resolved";
                lot.Item.ReconciledAt = now;
            }

            // Acceptance and invoicing resume only for the current version of an Active contract.
            foreach (var group in lots.GroupBy(l => l.Milestone))
            {
                var milestone = group.Key;
                if (contract.Status == "Active" && milestone.ContractVersion.VersionNo == contract.CurrentVersionNo)
                    OfftakeService.FinalizeInspection(milestone, group.Sum(l => l.Item.AcceptedQuantity!.Value), now,
                        input.SettleWithinTolerance);
            }

            foreach (var request in ticket.DisputeEvidenceRequests.Where(r => r.RequestStatus == DisputeTicket.EvidenceRequestPending))
                request.RequestStatus = DisputeTicket.EvidenceRequestClosed;
            ticket.TicketStatus = "Resolved";
            ticket.FaultParty = input.FaultParty;
            ticket.ResolutionNotes = reason;
            ticket.DecisionAt = now;
            ticket.ResolvedAt = now;
            ticket.AssignedStaffUserId = actor.UserId;

            var summary = $"Hồ sơ DSP-{id}. {OfftakeDisputeMessages.FaultLabel(input.FaultParty)} "
                + string.Join("; ", lots.Select(l => $"{l.Item.OrderItemBatchAllocation.OrderItem.ProductNameSnapshot}: "
                    + l.Item.AcceptedQuantity!.Value.ToString("0.###", Vietnam)))
                + ". " + reason;
            foreach (var notice in OfftakeContractNotices.Create(contract, [farmerUser, buyerUser], "MSG-OC-23",
                         $"delivery-dispute:{id}:decision", now, summary))
            {
                repository.AddNotification(notice);
            }
            repository.AddAudit(Audit(contract.B2bcontractId, AuditAction, new
            {
                ticketId = id,
                input.FaultParty,
                before,
                after = lots.Select(l => new { l.Item.ShipmentItemId, l.Item.AcceptedQuantity }),
            }, reason, now));
            await unitOfWork.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return FeatureResult<object>.Ok(new { message = $"{OfftakeDisputeMessages.Saved} DSP-{id}.", status = "Resolved" });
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

    public async Task<string?> EvidencePathAsync(long id, long evidenceId, CancellationToken ct)
    {
        if (!await repository.CanReviewAsync(actor.UserId, ct))
            return null;
        var ticket = await repository.FindAsync(id, tracked: false, ct);
        var evidence = ticket?.DisputeEvidences.FirstOrDefault(e => e.DisputeEvidenceId == evidenceId);
        return evidence is { FileUrl.Length: > 0 } ? files.Resolve(evidence.SubmittedByUserId, evidence.FileUrl) : null;
    }

    /// <summary>
    /// UC-WB-07 / UC-FAR-08: either party of the contract adds an explanation and files to the shared ticket.
    /// Answers that party's open evidence request and notifies Customer Support.
    /// </summary>
    public async Task<FeatureResult<object>> SubmitPartyEvidenceAsync(
        long id, OfftakeDisputePartyEvidenceInput input, CancellationToken ct)
    {
        var note = input.Note?.Trim();
        if (note is not { Length: >= 1 and <= 500 })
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

            foreach (var url in evidence)
            {
                ticket.DisputeEvidences.Add(new DisputeEvidence
                {
                    SubmittedByUserId = actor.UserId,
                    FileUrl = url,
                    Description = note,
                    SubmittedAt = now,
                    EvidenceRequestId = open.FirstOrDefault()?.EvidenceRequestId,
                });
            }
            foreach (var request in open)
                request.MarkAnswered(now);

            if (ticket.TicketStatus is "UnderReview" or DisputeTicket.StatusWaitingInfo)
            {
                List<long> reviewers = ticket.AssignedStaffUserId is long staff ? [staff] : await repository.ReviewersAsync(ct);
                foreach (var notice in OfftakeContractNotices.Create(contract, reviewers, "MSG-OC-18",
                             $"delivery-dispute:{id}:evidence-received:{now.Ticks}", now, $"Hồ sơ DSP-{id}."))
                {
                    repository.AddNotification(notice);
                }
            }
            var otherParty = actor.UserId == contract.FarmerProfile.UserId
                ? contract.WholesaleBuyerProfile.UserId : contract.FarmerProfile.UserId;
            foreach (var notice in OfftakeContractNotices.Create(contract, [otherParty], "MSG-OC-27",
                $"delivery-dispute:{id}:party:{now.Ticks}", now, $"DSP-{id}. {note}"))
                repository.AddNotification(notice);
            repository.AddAudit(Audit(contract.B2bcontractId, "DeliveryDisputeEvidence",
                new { ticketId = id, files = evidence.Count, answered = open.Select(r => r.EvidenceRequestId) }, note, now));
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

    /// <summary>Requests shown to Support and the parties: Pending, Answered, Expired or Closed.</summary>
    public static List<OfftakeDisputeRequestView> DescribeRequests(DisputeTicket ticket, long farmerUser, DateTime now) =>
        ticket.DisputeEvidenceRequests.OrderBy(r => r.RequestedAt).Select(r => new OfftakeDisputeRequestView(
            r.EvidenceRequestId,
            r.RequestedPartyUserId == farmerUser ? "Farmer" : "WholesaleBuyer",
            r.Instructions,
            Utc(r.RequestedAt),
            r.DueAt is { } due ? Utc(due) : null,
            Answered(ticket, r) ? "Answered"
                : r.RequestStatus != DisputeTicket.EvidenceRequestPending ? "Closed"
                : r.DueAt is { } d && d <= now ? "Expired" : "Pending")).ToList();

    internal static DateTime? PartyReplyDeadline(DisputeTicket ticket) =>
        OfftakeContractRules.OpenDispute(ticket) ? (ticket.LastPartyReplyAt ?? ticket.CreatedAt).Add(FirstResponseWindow) : null;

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
    /// The other party's first response window. A farmer's reply through UC-FAR-08 or a buyer upload on the
    /// ticket counts as the response.
    /// </summary>
    private static (string Party, DateTime DueAt, bool Answered)? FirstResponse(DisputeTicket ticket, long farmerUser, long buyerUser)
    {
        var other = ticket.SubmittedByUserId == farmerUser ? buyerUser : farmerUser;
        if (ticket.DisputeEvidenceRequests.Any(r => r.RequestedPartyUserId == other))
            return null;
        var due = Utc(ticket.CreatedAt).Add(FirstResponseWindow);
        return (other == farmerUser ? "Farmer" : "WholesaleBuyer", due,
            ticket.DisputeEvidences.Any(e => e.SubmittedByUserId == other));
    }

    private static bool Answered(DisputeTicket ticket, DisputeEvidenceRequest request) =>
        request.RespondedAt != null || ticket.DisputeEvidences.Any(e =>
            e.SubmittedByUserId == request.RequestedPartyUserId && e.SubmittedAt > request.RequestedAt);

    private static bool IsWaitingFor(DisputeTicket ticket, long party, DateTime now) =>
        ticket.DisputeEvidenceRequests.Any(r => r.RequestedPartyUserId == party
            && r.RequestStatus == DisputeTicket.EvidenceRequestPending && (r.DueAt == null || r.DueAt > now)
            && !Answered(ticket, r));

    private static List<(ShipmentItem Item, ContractMilestone Milestone)> Lots(DisputeTicket ticket) =>
        ticket.SellerOrder?.Shipments.Where(s => s.ContractMilestone != null)
            .SelectMany(s => s.ShipmentItems.Where(i => i.ReconciliationStatus == "Disputed")
                .Select(i => (i, s.ContractMilestone!)))
            .OrderBy(x => x.i.ShipmentItemId).ToList() ?? [];

    private async Task<List<OfftakeDiscrepancyReply>> RepliesAsync(long contractId, long ticketId, CancellationToken ct)
    {
        var replies = new List<OfftakeDiscrepancyReply>();
        foreach (var log in await repository.RepliesAsync(contractId, ct))
        {
            ContractDiscrepancyResponseRequest? input = null;
            try
            {
                using var json = JsonDocument.Parse(log.NewValue ?? "{}");
                if (json.RootElement.ValueKind == JsonValueKind.Object && json.RootElement.TryGetProperty("Input", out var element))
                    input = element.Deserialize<ContractDiscrepancyResponseRequest>();
            }
            catch (JsonException)
            {
            }
            if (input?.TicketId == ticketId)
                replies.Add(new(input.ShipmentItemId, input.ProposedQuantity, input.ProposedResolution, log.Reason, Utc(log.OccurredAt)));
        }
        return replies;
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

    private static string Party(long userId, long farmerUser, long? buyerUser = null) =>
        userId == farmerUser ? "Farmer" : buyerUser is null || userId == buyerUser ? "WholesaleBuyer" : "Support";

    private static DateTime Utc(DateTime value) => DateTime.SpecifyKind(value, DateTimeKind.Utc);

    private static string Local(DateTime utc) => utc.AddHours(7).ToString("dd/MM/yyyy HH:mm", Vietnam);

    private static FeatureResult<object> Fail(string code, string message) => FeatureResult<object>.Fail(code, message);

    private static FeatureResult<object> Field(string field, string message) =>
        new(null, new FeatureError("INVALID", message, new Dictionary<string, string[]> { [field] = [message] }));
}
