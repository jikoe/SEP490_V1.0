using System.Text.Json.Serialization;
using AgriSustain.Domain.Entities;

namespace AgriSustain.Application.DTOs.Offtake;

public sealed record TerminationCommand(string Action, long? RequestId, string? Reason,
    string? SettlementTerms, decimal? RefundAmount, string? EvidenceUrl);

public sealed record TerminationView(long Id, string Kind, string RequestStatus, string Reason,
    string? SettlementTerms, decimal? RefundAmount, bool RequestedByMe, DateTime? ResolvedAt)
{
    public decimal? SettlementAmount => RefundAmount;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DecisionReason { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool HasEvidence { get; init; }
    public static TerminationView? From(ContractTerminationRequest? request, long userId, bool forBuyer = false) =>
        request is null ? null : new(request.ContractTerminationRequestId, request.RequestKind ?? "Breach",
            request.RequestStatus, request.Reason,
            forBuyer ? request.SettlementProposal ?? request.SettlementTerms : request.SettlementTerms,
            request.SettlementAmount, request.RequestedByUserId == userId, request.ResolvedAt)
        {
            DecisionReason = forBuyer ? request.DecisionReason : null,
            HasEvidence = forBuyer && !string.IsNullOrWhiteSpace(request.EvidenceUrl)
        };
}
