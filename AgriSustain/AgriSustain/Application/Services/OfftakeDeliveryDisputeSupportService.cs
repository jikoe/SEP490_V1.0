using System.Security.Cryptography;
using System.Text.Json;
using AgriSustain.Application.Common;
using AgriSustain.Application.DTOs.Offtake;
using AgriSustain.Application.Interfaces;
using AgriSustain.Domain.Entities;
using AgriSustain.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;

namespace AgriSustain.Application.Services;

public sealed class OfftakeDeliveryDisputeSupportService(
    OfftakeDisputeRepository repository,
    OfftakeReviewRepository reviewAccess,
    IOfftakeRepository contracts,
    IUseCaseUnitOfWork unitOfWork,
    ICurrentActor actor,
    IFarmerComplaintFiles files,
    TimeProvider clock)
{
    private static readonly string[] Findings = ["Farmer", "WholesaleBuyer"];
    private const int PageSize = 10;

    public async Task<FeatureResult<object>> ListAsync(OfftakeDeliveryDisputeQuery input, CancellationToken ct)
    {
        if (!await reviewAccess.CanReviewAsync(actor.UserId, ct)) return Forbidden();
        var key = input.Keyword?.Trim() ?? "";
        var status = input.Status ?? "";
        if (key.Length > 100 || input.Page is < 1 or > 1_000_000
            || status is not ("" or "PendingReview" or "UnderReview" or "WaitingEvidence" or "Resolved"))
            return Fail("INVALID", OfftakeDisputeMessages.InvalidFilter);

        var now = clock.GetUtcNow().UtcDateTime;
        var query = repository.Tickets().AsNoTracking().Where(t => t.SupportReferredAt != null);
        if (key.Length > 0)
        {
            var idText = key.StartsWith("DSP-", StringComparison.OrdinalIgnoreCase) ? key[4..] : key;
            if (idText.StartsWith("SH-", StringComparison.OrdinalIgnoreCase)) idText = idText[3..];
            long number = long.TryParse(idText, out var value) ? value : 0;
            query = query.Where(t => t.B2bcontract!.ContractNumber.Contains(key)
                || number > 0 && (t.DisputeTicketId == number || t.ShipmentId == number));
        }

        var active = query.Select(t => new
        {
            Ticket = t,
            Waiting = t.DisputeEvidenceRequests.Any(r => r.RequestStatus == DisputeTicket.EvidenceRequestPending
                && r.RespondedAt == null && (r.DueAt ?? r.RequestedAt.AddHours(48)) > now),
        });
        active = status switch
        {
            "PendingReview" => active.Where(x => x.Ticket.TicketStatus == "Open"),
            "WaitingEvidence" => active.Where(x => (x.Ticket.TicketStatus == "UnderReview"
                || x.Ticket.TicketStatus == "WaitingCustomerInfo") && x.Waiting),
            "UnderReview" => active.Where(x => (x.Ticket.TicketStatus == "UnderReview"
                || x.Ticket.TicketStatus == "WaitingCustomerInfo") && !x.Waiting),
            "Resolved" => active.Where(x => x.Ticket.TicketStatus == "Resolved" || x.Ticket.TicketStatus == "Closed"
                || x.Ticket.TicketStatus == "Rejected"),
            _ => active,
        };
        int total = await active.CountAsync(ct);
        var page = Math.Min(input.Page, Math.Max(1, (total + PageSize - 1) / PageSize));
        var paged = await active.OrderByDescending(x => x.Ticket.SupportReferredAt)
            .ThenByDescending(x => x.Ticket.DisputeTicketId)
            .Skip((page - 1) * PageSize).Take(PageSize)
            .Select(x => new
            {
                id = x.Ticket.DisputeTicketId,
                x.Ticket.B2bcontract!.ContractNumber,
                x.Ticket.ShipmentId,
                referredAt = x.Ticket.SupportReferredAt,
                party = x.Ticket.SupportReferredByUserId == x.Ticket.B2bcontract.FarmerProfile.UserId ? "Farmer" : "WholesaleBuyer",
                status = x.Ticket.TicketStatus == "Open" ? "PendingReview"
                    : x.Ticket.TicketStatus == "Resolved" || x.Ticket.TicketStatus == "Closed"
                        || x.Ticket.TicketStatus == "Rejected" ? "Resolved" : x.Waiting ? "WaitingEvidence" : "UnderReview",
                ticketStatus = x.Ticket.TicketStatus,
                supportResponseAt = x.Ticket.SupportResponseAt,
                evidenceRequests = x.Ticket.DisputeEvidenceRequests.Select(r => new
                {
                    r.RequestStatus,
                    r.RequestedPartyUserId,
                    r.RequestedAt,
                    r.DueAt,
                    r.RespondedAt,
                }).ToList(),
            }).ToListAsync(ct);
        var rows = paged.Select(x =>
        {
            var stub = new DisputeTicket
            {
                TicketStatus = x.ticketStatus,
                SupportReferredAt = x.referredAt,
                SupportResponseAt = x.supportResponseAt,
            };
            foreach (var r in x.evidenceRequests)
            {
                stub.DisputeEvidenceRequests.Add(new DisputeEvidenceRequest
                {
                    RequestStatus = r.RequestStatus,
                    RequestedPartyUserId = r.RequestedPartyUserId,
                    RequestedAt = r.RequestedAt,
                    DueAt = r.DueAt,
                    RespondedAt = r.RespondedAt,
                });
            }
            var decisionReadyAt = OfftakeDisputeService.DecisionReadyAt(stub, now);
            var slaDueAt = decisionReadyAt?.Add(OfftakeDisputeService.SupportDecisionSla);
            return new
            {
                x.id,
                x.ContractNumber,
                x.ShipmentId,
                x.referredAt,
                x.party,
                x.status,
                decisionReadyAt,
                slaDueAt,
                isDecisionSlaOverdue = slaDueAt is DateTime due && due <= now,
            };
        }).ToList();
        return FeatureResult<object>.Ok(new { rows, total, page, pageSize = PageSize });
    }

    public async Task<FeatureResult<object>> DetailAsync(long id, CancellationToken ct)
    {
        if (!await reviewAccess.CanReviewAsync(actor.UserId, ct)) return Forbidden();
        var ticket = await repository.FindAsync(id, tracked: false, ct);
        if (ticket?.SupportReferredAt is null || ticket.B2bcontract is not { } contract) return Missing();
        var shipment = await ShipmentAsync(ticket, contract, ct);
        if (shipment is null) return Fail("CONFLICT", OfftakeDisputeMessages.ReconcileFirst);
        var history = await repository.HistoryAsync(contract.B2bcontractId, ct);
        var now = clock.GetUtcNow().UtcDateTime;
        var farmerId = contract.FarmerProfile.UserId;
        var buyerId = contract.WholesaleBuyerProfile.UserId;
        var messages = OfftakeDisputeConversation.Entries(history, ticket, farmerId, buyerId);
        var decision = OfftakeDisputeConversation.Decision(history, ticket);
        var reviewNote = await repository.LatestReviewNoteAsync(id, ct);
        var decisionLots = decision?.Lots.ToDictionary(l => l.ItemId) ?? [];
        var activeLots = shipment.ShipmentItems.Where(i => IsAffected(i) || decisionLots.ContainsKey(i.ShipmentItemId));
        return FeatureResult<object>.Ok(new
        {
            id, contract.ContractNumber, shipment.ShipmentId, status = OfftakeDisputeService.PartyDisplayStatus(ticket, now),
            party = ticket.SupportReferredByUserId == farmerId ? "Farmer" : "WholesaleBuyer",
            reason = messages.LastOrDefault(m => m.Kind == "Referral")?.Note ?? ticket.Description,
            dueAt = OfftakeDisputeService.PartyReplyDeadline(ticket, now),
            decisionReadyAt = OfftakeDisputeService.DecisionReadyAt(ticket, now),
            slaDueAt = OfftakeDisputeService.DecisionSlaDueAt(ticket, now),
            isDecisionSlaOverdue = OfftakeDisputeService.IsDecisionSlaOverdue(ticket, now),
            waitingForParty = OfftakeDisputeService.WaitingParty(ticket, farmerId, now),
            canTake = ticket.TicketStatus == DisputeTicket.StatusOpen,
            canRequest = CanReview(ticket),
            canDecide = CanReview(ticket) && CanDecide(ticket, now),
            reviewNote = ticket.IsAwaitingDecision && reviewNote is not null
                ? new { reason = reviewNote.Reason, at = Utc(reviewNote.OccurredAt) } : null,
            version = Version(ticket, history, shipment, reviewNote?.AuditLogId),
            evidence = ticket.DisputeEvidences.Where(e => !string.IsNullOrWhiteSpace(e.FileUrl)).OrderBy(e => e.SubmittedAt)
                .Select(e => new { id = e.DisputeEvidenceId, e.Description, at = Utc(e.SubmittedAt),
                    party = e.SubmittedByUserId == farmerId ? "Farmer" : "WholesaleBuyer" }),
            requests = ticket.DisputeEvidenceRequests.OrderBy(r => r.RequestedAt).Select(r => new
            {
                party = r.RequestedPartyUserId == farmerId ? "Farmer" : "WholesaleBuyer",
                r.Instructions, requestedAt = Utc(r.RequestedAt), dueAt = r.ResponseDeadline,
                respondedAt = Utc(r.RespondedAt), status = OfftakeDisputeConversation.RequestStatus(r, now),
            }),
            messages,
            lots = activeLots.OrderBy(i => i.ShipmentItemId).Select(i =>
            {
                decisionLots.TryGetValue(i.ShipmentItemId, out var decided);
                return new
                {
                    itemId = i.ShipmentItemId, batch = i.OrderItemBatchAllocation.HarvestBatch.BatchCode,
                    unit = i.OrderItemBatchAllocation.OrderItem.UnitSnapshot, shipped = i.ShippedQuantity,
                    received = decided is null ? i.ReceivedQuantity : decided.PreviousReceived,
                    accepted = decided is null ? i.AcceptedQuantity : decided.PreviousAccepted,
                    finalReceived = decided?.Received, finalAccepted = decided?.Accepted,
                };
            }).ToList(),
            result = decision is null ? null : new
            {
                decision.Finding, decision.Reason, decidedAt = decision.ResolvedAt,
                reviewer = ticket.AssignedStaffUserId is long staff ? await repository.ReviewerNameAsync(staff, ct) : null,
                remaining = contract.Status == "Terminated" ? (decimal?)null :
                    Math.Max(0, (shipment.ContractMilestone!.DeliveryQuantity ?? 0) - shipment.ContractMilestone.AcceptedQuantity),
            },
        });
    }

    public Task<FeatureResult<object>> TakeAsync(long id, CancellationToken ct) =>
        ChangeAsync(id, (ticket, _, _) =>
        {
            if (ticket.TicketStatus == DisputeTicket.StatusUnderReview && ticket.AssignedStaffUserId == actor.UserId)
                return Task.FromResult(Ok(OfftakeDisputeMessages.Taken));
            if (ticket.TicketStatus != DisputeTicket.StatusOpen) return Task.FromResult(Stale());
            ticket.TicketStatus = DisputeTicket.StatusUnderReview;
            ticket.AssignedStaffUserId = actor.UserId;
            return Task.FromResult(Ok(OfftakeDisputeMessages.Taken));
        }, ct);

    public Task<FeatureResult<object>> RequestEvidenceAsync(long id, OfftakeDeliveryEvidenceRequest input, CancellationToken ct) =>
        ChangeAsync(id, (ticket, contract, now) =>
        {
            if (!CanReview(ticket)) return Task.FromResult(Stale());
            var note = input.Note?.Trim();
            var due = now.Add(OfftakeDisputeService.ReplyWindow);
            if (note is not { Length: >= 1 and <= 500 }
                || input.Party is not ("Farmer" or "WholesaleBuyer" or "Both"))
                return Task.FromResult(Field("note", OfftakeDisputeMessages.EvidenceRequest));
            long[] target = input.Party switch
            {
                "Farmer" => [contract.FarmerProfile.UserId],
                "WholesaleBuyer" => [contract.WholesaleBuyerProfile.UserId],
                _ => [contract.FarmerProfile.UserId, contract.WholesaleBuyerProfile.UserId],
            };
            if (target.Any(user => ticket.HasOpenRequestFor(user, now)))
                return Task.FromResult(Fail("CONFLICT", OfftakeDisputeMessages.DuplicateRequest));

            foreach (var user in target)
            {
                ticket.RequestInformation(user, note, actor.UserId, now, due - now);
                foreach (var n in OfftakeContractNotices.Create(contract, [user], "MSG-OC-17",
                    $"delivery-dsp:{id}:request:{user}:{now.Ticks}", now,
                    $"DSP-{id}. {note} Hạn phản hồi: {due.AddHours(7):dd/MM/yyyy HH:mm}."))
                    repository.AddNotification(n);
            }
            return Task.FromResult(Ok(OfftakeDisputeMessages.EvidenceRequested));
        }, ct);

    public Task<FeatureResult<object>> DeferAsync(long id, OfftakeDeliveryReviewNote input, CancellationToken ct) =>
        ChangeAsync(id, async (ticket, contract, now) =>
        {
            if (!CanReview(ticket)) return Stale();
            if (!CanDecide(ticket, now)) return Fail("CONFLICT", OfftakeDisputeMessages.Waiting);
            var reason = input.Reason?.Trim();
            if (reason is not { Length: >= 1 and <= 500 })
                return Field("reason", OfftakeDisputeMessages.InvalidReviewNote);

            var shipment = await ShipmentAsync(ticket, contract, ct);
            if (shipment is null) return Fail("CONFLICT", OfftakeDisputeMessages.ReconcileFirst);
            var history = await repository.HistoryAsync(contract.B2bcontractId, ct);
            var reviewNote = await repository.LatestReviewNoteAsync(id, ct);
            if (input.Version != Version(ticket, history, shipment, reviewNote?.AuditLogId)) return Stale();

            ticket.TicketStatus = DisputeTicket.StatusUnderReview;
            if (reviewNote?.Reason != reason)
            {
                repository.AddAudit(new AuditLog
                {
                    EntityType = OfftakeDisputeRepository.ReviewAuditEntity,
                    EntityId = id,
                    PerformedByUserId = actor.UserId,
                    Action = OfftakeDisputeRepository.ReviewDeferredAction,
                    Reason = reason,
                    OccurredAt = now,
                });
            }
            return Ok(OfftakeDisputeMessages.ReviewDeferred);
        }, ct);

    public Task<FeatureResult<object>> DecideAsync(long id, OfftakeDeliveryDecision input, CancellationToken ct) =>
        ChangeAsync(id, async (ticket, contract, now) =>
        {
            if (!CanReview(ticket)) return Stale();
            if (!CanDecide(ticket, now)) return Fail("CONFLICT", OfftakeDisputeMessages.Waiting);
            var reason = input.Reason?.Trim();
            if (!Findings.Contains(input.Finding ?? ""))
                return Field("finding", OfftakeDisputeMessages.InvalidDecision);
            if (reason is not { Length: >= 1 and <= 500 })
                return Field("reason", OfftakeDisputeMessages.InvalidDecision);
            var shipment = await ShipmentAsync(ticket, contract, ct);
            if (shipment?.ContractMilestone is not { } milestone || contract.Status is not ("Active" or "Terminated"))
                return Fail("CONFLICT", OfftakeDisputeMessages.ReconcileFirst);
            var history = await repository.HistoryAsync(contract.B2bcontractId, ct);
            var reviewNote = await repository.LatestReviewNoteAsync(id, ct);
            if (input.Version != Version(ticket, history, shipment, reviewNote?.AuditLogId)) return Stale();
            var affected = shipment.ShipmentItems.Where(IsAffected).ToDictionary(i => i.ShipmentItemId);
            var lines = input.Lots ?? [];
            if (affected.Count == 0 || lines.Count != affected.Count
                || lines.Select(l => l.ItemId).Distinct().Count() != lines.Count
                || lines.Any(l => !affected.TryGetValue(l.ItemId, out var item)
                    || l.Accepted < 0 || l.Received < l.Accepted || l.Received > item.ShippedQuantity
                    || decimal.Round(l.Received, 3) != l.Received || decimal.Round(l.Accepted, 3) != l.Accepted))
                return Field("lots", OfftakeDisputeMessages.InvalidQuantity);
            if (milestone.Invoices.Any(i => i.InvoiceStatus != "Cancelled"
                && i.InvoiceLines.Any(l => l.ShipmentItemId is long itemId && affected.ContainsKey(itemId))))
                return Fail("CONFLICT", OfftakeDisputeMessages.ReconcileFirst);

            var snapshots = new List<OfftakeDeliveryLotDecision>();
            foreach (var line in lines)
            {
                var item = affected[line.ItemId];
                snapshots.Add(new(line.ItemId, item.ReceivedQuantity, item.AcceptedQuantity, line.Received, line.Accepted));
                item.ReceivedQuantity = line.Received;
                item.AcceptedQuantity = line.Accepted;
                item.ReconciliationStatus = "Resolved";
                item.ReconciledAt = now;
            }
            shipment.ReceivedAt ??= now;
            shipment.DeliveredAt ??= now;
            shipment.ShipmentStatus = "Received";
            shipment.SellerOrder.ReceivedAt ??= now;
            shipment.SellerOrder.Status = "Received";
            shipment.SellerOrder.Order.OrderStatus = "Received";
            foreach (var request in ticket.DisputeEvidenceRequests.Where(r =>
                r.IsOpenFor(r.RequestedPartyUserId) && r.ResponseDeadline <= now))
                request.RequestStatus = DisputeTicket.EvidenceRequestExpired;
            ticket.RecordDecision("Resolved", input.Finding!, null, reason, actor.UserId, now);
            OfftakeService.FinalizeInspection(milestone, lines.Sum(l => l.Accepted), now, false);
            repository.AddAudit(new AuditLog
            {
                EntityType = "FarmerOfftakeContract", EntityId = contract.B2bcontractId,
                PerformedByUserId = actor.UserId, Action = OfftakeDisputeConversation.DecisionAction,
                Reason = reason, OccurredAt = now,
                NewValue = JsonSerializer.Serialize(new { Input = new OfftakeDeliveryDecisionAudit(id, input.Finding!, snapshots) }),
            });
            foreach (var n in OfftakeContractNotices.Create(contract,
                [contract.FarmerProfile.UserId, contract.WholesaleBuyerProfile.UserId], "MSG-CS-10",
                $"delivery-dsp:{id}:resolved", now, $"DSP-{id}. {reason}"))
                repository.AddNotification(n);
            return Ok(OfftakeDisputeMessages.DecisionSaved);
        }, ct);

    public async Task<string?> EvidencePathAsync(long id, long evidenceId, CancellationToken ct)
    {
        if (!await reviewAccess.CanReviewAsync(actor.UserId, ct)) return null;
        var ticket = await repository.FindAsync(id, tracked: false, ct);
        if (ticket?.SupportReferredAt is null) return null;
        var item = ticket.DisputeEvidences.SingleOrDefault(e => e.DisputeEvidenceId == evidenceId);
        return item is null || string.IsNullOrWhiteSpace(item.FileUrl) ? null : files.Resolve(item.SubmittedByUserId, item.FileUrl);
    }

    private async Task<FeatureResult<object>> ChangeAsync(long id,
        Func<DisputeTicket, B2bcontract, DateTime, Task<FeatureResult<object>>> action, CancellationToken ct)
    {
        if (!await reviewAccess.CanReviewAsync(actor.UserId, ct)) return Forbidden();
        try
        {
            await using var tx = await unitOfWork.BeginAsync(ct);
            if (!await repository.LockAsync(id, ct)
                || await repository.FindAsync(id, tracked: true, ct) is not { SupportReferredAt: not null, B2bcontract: { } contract } ticket)
                return Missing();
            var result = await action(ticket, contract, clock.GetUtcNow().UtcDateTime);
            if (result.Error != null) return result;
            await unitOfWork.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return result;
        }
        catch (DbUpdateException)
        {
            return Stale();
        }
    }

    private async Task<Shipment?> ShipmentAsync(DisputeTicket ticket, B2bcontract contract, CancellationToken ct)
    {
        var id = ticket.ShipmentId ?? (ticket.SellerOrderId is long seller ? await repository.SingleShipmentAsync(seller, ct) : null);
        return id is long shipmentId
            ? await contracts.FindShipmentForInspectionAsync(contract.WholesaleBuyerProfileId, contract.B2bcontractId, shipmentId, ct)
            : null;
    }

    private bool CanReview(DisputeTicket t) => t.AssignedStaffUserId == actor.UserId
        && t.TicketStatus is DisputeTicket.StatusUnderReview or DisputeTicket.StatusWaitingInfo;
    private static bool CanDecide(DisputeTicket t, DateTime now) =>
        !OfftakeDisputeService.InitialResponsePending(t, now) && !OfftakeDisputeService.PendingEvidence(t, now).Any();
    private static bool IsAffected(ShipmentItem i) => i.ReconciliationStatus is "Pending" or "Disputed";
    private static DateTime? Utc(DateTime? value) => value.HasValue ? DateTime.SpecifyKind(value.Value, DateTimeKind.Utc) : null;
    private static string Version(DisputeTicket t, IEnumerable<AuditLog> history, Shipment shipment, long? reviewNoteId)
    {
        var stamp = JsonSerializer.SerializeToUtf8Bytes(new
        {
            t.TicketStatus, t.AssignedStaffUserId, t.SupportResponseAt, t.LastPartyReplyAt,
            Requests = t.DisputeEvidenceRequests.OrderBy(r => r.EvidenceRequestId).Select(r => new { r.EvidenceRequestId, r.RequestStatus, r.RespondedAt, r.DueAt }),
            Lots = shipment.ShipmentItems.OrderBy(i => i.ShipmentItemId).Select(i => new
            {
                i.ShipmentItemId, i.ShippedQuantity, i.ReceivedQuantity, i.AcceptedQuantity, i.ReconciliationStatus,
            }),
            LastCaseAction = history.Where(a => OfftakeDisputeConversation.Input<DisputeEntryAudit>(a)?.TicketId == t.DisputeTicketId)
                .Select(a => a.AuditLogId).DefaultIfEmpty().Max(),
            LastReviewNote = reviewNoteId,
        });
        return Convert.ToHexString(SHA256.HashData(stamp));
    }

    private static FeatureResult<object> Ok(string message) => FeatureResult<object>.Ok(new { message });
    private static FeatureResult<object> Missing() => Fail("NOT_FOUND", OfftakeDisputeMessages.NotFound);
    private static FeatureResult<object> Forbidden() => Fail("FORBIDDEN", OfftakeWorkflowMessages.Forbidden);
    private static FeatureResult<object> Stale() => Fail("CONFLICT", OfftakeDisputeMessages.Stale);
    private static FeatureResult<object> Fail(string code, string message) => FeatureResult<object>.Fail(code, message);
    private static FeatureResult<object> Field(string field, string message) =>
        new(null, new FeatureError("INVALID", message, new Dictionary<string, string[]> { [field] = [message] }));
}
