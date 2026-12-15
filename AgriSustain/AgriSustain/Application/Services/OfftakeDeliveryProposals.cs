using System.Text.Json;
using AgriSustain.Domain.Entities;

namespace AgriSustain.Application.Services;

internal static class OfftakeDeliveryProposals
{
    internal const string ShortageAction = "ShortageProposal";
    internal const string ShortageType = "ShortageSettlement";
    internal const string RescheduleType = "Reschedule";
    private static readonly JsonSerializerOptions AuditJson = new() { PropertyNameCaseInsensitive = true };

    internal static IReadOnlyList<Proposal> Read(IEnumerable<AuditLog> history)
    {
        var rows = history.OrderByDescending(x => x.AuditLogId).ToList();
        var decisions = rows.Where(x => x.Action == OfftakeScheduleService.DecisionAction)
            .Select(x => (Entry: Parse<OfftakeScheduleService.ScheduleOutcome>(x.NewValue), Auto: x.PerformedByUserId == null))
            .Where(x => x.Entry is not null)
            .ToLookup(x => x.Entry!.RequestId);
        var settlements = rows.Where(x => x.Action == OfftakeContractRules.ShortageSettledAction)
            .Select(x => (Entry: Parse<Settlement>(x.NewValue), x.Reason))
            .Where(x => x.Entry is not null)
            .ToLookup(x => x.Entry!.ProposalId ?? x.Entry.RequestId);

        var results = new List<Proposal>();
        var milestonesWithNewerShortage = new HashSet<long>();
        var milestonesWithPendingProposal = new HashSet<long>();
        foreach (var row in rows.Where(x => x.Action is "Delay" or ShortageAction))
        {
            var input = Parse<Submission>(row.NewValue)?.Input;
            if (input is not { MilestoneId: > 0, Quantity: > 0 })
                continue;

            var shortage = row.Action == ShortageAction || input.Kind == OfftakeScheduleService.Shortage;
            var decisionRow = decisions[row.AuditLogId].FirstOrDefault();
            var decision = decisionRow.Entry;
            var settlement = settlements[row.AuditLogId].FirstOrDefault(x => x.Entry!.MilestoneId == input.MilestoneId);
            var status = settlement.Entry is not null ? "Applied"
                : decision is null ? "Pending" : decision.Approve ? "Approved" : "Rejected";
            if (shortage && !milestonesWithNewerShortage.Add(input.MilestoneId) && status == "Approved")
                status = "Superseded";
            if (status == "Pending" && !milestonesWithPendingProposal.Add(input.MilestoneId))
                status = "Superseded";

            var submittedAt = DateTime.SpecifyKind(row.OccurredAt, DateTimeKind.Utc);
            results.Add(new(row.AuditLogId, input.MilestoneId, shortage ? ShortageType : RescheduleType,
                shortage ? null : input.ProposedDate, input.Quantity, row.Reason, status, decision, settlement.Reason)
            {
                SubmittedAt = submittedAt,
                ResponseDeadlineAt = OfftakeContractRules.ProposalResponseDeadline(submittedAt),
                AutoRejected = decision is { Approve: false } && decisionRow.Auto,
            });
        }

        return results;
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
        string? SettlementReason)
    {
        public string Kind => ProposalType == ShortageType ? OfftakeScheduleService.Shortage : RescheduleType;
        public DateTime SubmittedAt { get; init; }
        public DateTime ResponseDeadlineAt { get; init; }
        public bool AutoRejected { get; init; }
    }

    private sealed record Submission(ProposalInput? Input);
    private sealed record ProposalInput(long MilestoneId, decimal Quantity, string? Kind, DateOnly? ProposedDate);
    private sealed record Settlement(long? ProposalId, long? RequestId, long MilestoneId);
}