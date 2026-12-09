using System.Text.Json;
using AgriSustain.Domain.Entities;

namespace AgriSustain.Application.Services;

/// <summary>Delivery proposal history used by the wholesale buyer in UC-WB-07.</summary>
internal static class OfftakeDeliveryProposals
{
    // A shortage submission records Input.MilestoneId and Input.Quantity, where Quantity is the proposed total.
    internal const string ShortageAction = "ShortageProposal";
    internal const string ShortageType = "ShortageSettlement";
    internal const string RescheduleType = "Reschedule";
    private static readonly JsonSerializerOptions AuditJson = new() { PropertyNameCaseInsensitive = true };

    internal static IReadOnlyList<Proposal> Read(IReadOnlyList<AuditLog> history)
    {
        var proposals = OfftakeScheduleService.ReadSchedule(history)
            .Select(x => new Proposal(x.Id, x.MilestoneId, RescheduleType, x.Date, x.Quantity,
                x.Reason, x.Status, x.Decision))
            .ToList();
        var decisions = history.Where(x => x.Action == OfftakeScheduleService.DecisionAction)
            .OrderBy(x => x.AuditLogId)
            .Select(x => Parse<OfftakeScheduleService.ScheduleOutcome>(x.NewValue))
            .OfType<OfftakeScheduleService.ScheduleOutcome>().ToLookup(x => x.RequestId);
        var applied = history.Where(x => x.Action == OfftakeContractRules.ShortageSettledAction)
            .Select(x => (Entry: Parse<Settlement>(x.NewValue), x.Reason))
            .Where(x => x.Entry is { ProposalId: > 0 })
            .ToLookup(x => (x.Entry?.ProposalId, x.Entry?.MilestoneId));
        foreach (var row in history.Where(x => x.Action == ShortageAction))
        {
            var input = Parse<Submission>(row.NewValue)?.Input;
            if (input is not { MilestoneId: > 0, Quantity: > 0 })
                continue;

            var decision = decisions[row.AuditLogId].FirstOrDefault();
            var settlement = applied[(row.AuditLogId, input.MilestoneId)].FirstOrDefault().Reason;
            var status = settlement is not null ? "Applied"
                : decision is null ? "Pending" : decision.Approve ? "Approved" : "Rejected";
            proposals.Add(new(row.AuditLogId, input.MilestoneId, ShortageType, null, input.Quantity,
                row.Reason, status, decision, settlement));
        }

        var latestShortage = proposals.Where(x => x.ProposalType == ShortageType)
            .ToLookup(x => x.MilestoneId);
        var latestPending = proposals.Where(x => x.Status == "Pending").ToLookup(x => x.MilestoneId);
        return proposals.Select(x =>
        {
            bool newerShortage = x.ProposalType == ShortageType && x.Status == "Approved"
                && latestShortage[x.MilestoneId].Any(newer => newer.Id > x.Id);
            bool newerPending = x.Status == "Pending"
                && latestPending[x.MilestoneId].Any(newer => newer.Id > x.Id);
            return newerShortage || newerPending ? x with { Status = "Superseded" } : x;
        }).OrderByDescending(x => x.Id).ToList();
    }

    internal static Proposal? ApprovedFor(IEnumerable<Proposal> proposals, long milestoneId)
    {
        var sameMilestone = proposals.Where(x => x.MilestoneId == milestoneId).ToList();
        return sameMilestone.Any(x => x.Status == "Pending") ? null
            : sameMilestone.FirstOrDefault(x => x is { ProposalType: ShortageType, Status: "Approved" });
    }

    private static T? Parse<T>(string? value) where T : class
    {
        if (value is null) return null;
        try
        {
            return JsonSerializer.Deserialize<T>(value, AuditJson);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    internal sealed record Proposal(long Id, long MilestoneId, string ProposalType, DateOnly? Date,
        decimal Quantity, string? Reason, string Status, OfftakeScheduleService.ScheduleOutcome? Decision,
        string? SettlementReason = null);

    private sealed record Submission(ShortageInput? Input);
    private sealed record ShortageInput(long MilestoneId, decimal Quantity);
    private sealed record Settlement(long ProposalId, long MilestoneId);
}
