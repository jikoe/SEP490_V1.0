namespace AgriSustain.Application.DTOs.Offtake;

public sealed record OfftakeReviewQuery(string? Keyword, string? Status = "PendingReview", int Page = 1);

public sealed record OfftakeReviewInput(
    string? Decision,
    string? Reason,
    string? FaultParty,
    string? SettlementBasis,
    string? Disposition,
    decimal Amount,
    decimal AdditionalAmount,
    string? AdditionalBeneficiary);
