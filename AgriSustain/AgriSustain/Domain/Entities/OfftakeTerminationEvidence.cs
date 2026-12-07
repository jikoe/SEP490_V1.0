namespace AgriSustain.Domain.Entities;

public sealed class OfftakeTerminationEvidence
{
    public long OfftakeTerminationEvidenceId { get; set; }
    public long ContractTerminationRequestId { get; set; }
    public long UserId { get; set; }
    public string? RequestedParty { get; set; }
    public DateTime? DueAt { get; set; }
    public long? ResponseToId { get; set; }
    public string? FileUrl { get; set; }
    public string Note { get; set; } = "";
    public DateTime CreatedAt { get; set; }
}
