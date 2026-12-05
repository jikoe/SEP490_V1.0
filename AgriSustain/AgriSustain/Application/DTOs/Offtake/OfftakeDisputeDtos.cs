namespace AgriSustain.Application.DTOs.Offtake;

/// <summary>UC-WB-07: a party adds a message and up to 5 files to the shared DSP ticket.</summary>
public sealed record OfftakeDisputePartyEvidenceInput(string? Note, IReadOnlyList<string>? Evidence);

/// <summary>UC-WB-06: withdraw the buyer's own open termination request.</summary>
public sealed record OfftakeTerminationCancel(long? RequestId);
