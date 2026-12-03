using AgriSustain.Domain.Entities;

namespace AgriSustain.Application.DTOs.Offtake;

public sealed record TerminationCommand(string Action, long? RequestId, string? Reason,
    string? SettlementTerms, decimal? RefundAmount, string? EvidenceUrl);

public sealed record TerminationView(long Id, string Kind, string RequestStatus, string Reason,
    string? SettlementTerms, decimal? RefundAmount, bool RequestedByMe, DateTime? ResolvedAt)
{
    public decimal? SettlementAmount => RefundAmount;
    public static TerminationView? From(ContractTerminationRequest? request, long userId) =>
        request is null ? null : new(request.ContractTerminationRequestId, request.RequestKind ?? "Breach",
            request.RequestStatus, request.Reason, request.SettlementTerms, request.SettlementAmount,
            request.RequestedByUserId == userId, request.ResolvedAt);
}
