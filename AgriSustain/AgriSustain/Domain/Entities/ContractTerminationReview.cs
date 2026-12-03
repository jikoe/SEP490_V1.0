namespace AgriSustain.Domain.Entities;

public sealed class ContractTerminationReview
{
    public long ContractTerminationRequestId { get; set; }
    public long ReviewerUserId { get; set; }
    public string? FaultParty { get; set; }
    public string? SettlementBasis { get; set; }
    public string? Disposition { get; set; }
    public decimal Amount { get; set; }
    public decimal AdditionalAmount { get; set; }
    public string? AdditionalBeneficiary { get; set; }
    public string? FinanceStatus { get; set; }
}
