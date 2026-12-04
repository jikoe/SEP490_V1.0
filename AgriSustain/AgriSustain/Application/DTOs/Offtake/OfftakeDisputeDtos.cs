namespace AgriSustain.Application.DTOs.Offtake;

/// <summary>UC-CS-03 list filters. Status: UnderReview, WaitingEvidence, Open, Resolved or empty for all.</summary>
public sealed record OfftakeDisputeQuery(string? Keyword = null, string? Status = "UnderReview", int Page = 1);

/// <summary>UC-CS-03: Customer Support asks one party, or each party, for more evidence.</summary>
public sealed record OfftakeDisputeEvidenceRequestInput(string? Party, string? Note);

public sealed record OfftakeDisputeDecisionLine(long ItemId, decimal Accepted);

/// <summary>
/// UC-CS-03 final decision. FaultParty: Farmer, WholesaleBuyer or None (evidence does not establish fault).
/// </summary>
public sealed record OfftakeDisputeDecisionInput(
    string? FaultParty,
    string? Reason,
    IReadOnlyList<OfftakeDisputeDecisionLine>? Items,
    bool SettleWithinTolerance = true);

/// <summary>UC-WB-07 / UC-FAR-08: a party adds an explanation and files to the shared ticket.</summary>
public sealed record OfftakeDisputePartyEvidenceInput(string? Note, IReadOnlyList<string>? Evidence);

public sealed record OfftakeDisputeRequestView(
    long Id,
    string Party,
    string? Note,
    DateTime RequestedAt,
    DateTime? DueAt,
    string Status);

/// <summary>UC-WB-06: withdraw the buyer's own open termination request.</summary>
public sealed record OfftakeTerminationCancel(long? RequestId);
