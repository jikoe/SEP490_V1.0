namespace AgriSustain.Application.DTOs.Offtake;

/// <summary>UC-WB-07: a party adds a message and up to 5 files to the shared DSP ticket.</summary>
public sealed record OfftakeDisputePartyEvidenceInput(string? Note, IReadOnlyList<string>? Evidence)
{
    public long? RequestId { get; init; }
}

/// <summary>UC-WB-06: withdraw the buyer's own open termination request.</summary>
public sealed record OfftakeTerminationCancel(long? RequestId);


public sealed record OfftakeDisputeReferral(long ContractId, long ShipmentId, string? Note,
    IReadOnlyList<string>? Evidence, IReadOnlyList<long>? ExistingEvidenceIds);

public sealed record OfftakeDeliveryDisputeQuery(string? Keyword = null, string? Status = null, int Page = 1);

public sealed record OfftakeDeliveryEvidenceRequest(string? Party, string? Note, DateTimeOffset? Deadline);

public sealed record OfftakeDeliveryDecision(string? Finding, string? Reason, string? Version,
    IReadOnlyList<OfftakeDeliveryDecisionLot>? Lots);

public sealed record OfftakeDeliveryReviewNote(string? Reason, string? Version);

public sealed record OfftakeDeliveryDecisionLot(long ItemId, decimal Received, decimal Accepted);

public sealed record OfftakeDeliveryLotDecision(long ItemId, decimal? PreviousReceived, decimal? PreviousAccepted,
    decimal Received, decimal Accepted);

public sealed record OfftakeDeliveryDecisionAudit(long TicketId, string Finding,
    IReadOnlyList<OfftakeDeliveryLotDecision> Lots);

public sealed record OfftakeDisputeDecision(string? Finding, string? Reason, DateTime? ResolvedAt,
    IReadOnlyList<OfftakeDeliveryLotDecision> Lots);

public sealed record DisputeEntryAudit(long TicketId, int Files, string? Note = null,
    decimal? Quantity = null, IReadOnlyList<long>? EvidenceIds = null);

public sealed record OfftakeConversationEntry(string Party, DateTime At, string? Note, decimal? Quantity,
    IReadOnlyList<long> EvidenceIds, int Files, string Kind);
