using System.Text.Json;
using AgriSustain.Application.Common;
using AgriSustain.Application.DTOs.Offtake;
using AgriSustain.Application.Interfaces;
using AgriSustain.Domain.Entities;
using AgriSustain.Infrastructure.Repositories;

namespace AgriSustain.Application.Services;

public sealed record OfftakeScheduleDecision(bool Approve, string? Reason);
public sealed record OfftakeDepositReturn(int Version, string? Reason);

public sealed class OfftakeScheduleService(
    OfftakeReviewRepository repository,
    IUseCaseUnitOfWork work,
    ICurrentActor actor,
    TimeProvider clock)
{
    internal const string DecisionAction = "ScheduleDecision";
    internal const string Reschedule = "Reschedule";
    internal const string Shortage = "Shortage";

    internal static bool ValidShortage(ContractMilestone milestone, decimal quantity) =>
        quantity > 0 && quantity < milestone.DeliveryQuantity && quantity >= milestone.AcceptedQuantity
        && decimal.Round(quantity, 3) == quantity;

    internal static bool HasNegotiatedShortage(IEnumerable<AuditLog> history, long milestoneId) =>
        ReadSchedule(history).Any(x => x.MilestoneId == milestoneId && x.Kind == Shortage
            && x.Status is "Pending" or "Approved");

    internal static ScheduleEntry? ApprovedShortage(IEnumerable<ScheduleEntry> entries, long milestoneId)
    {
        var relevant = entries.Where(x => x.MilestoneId == milestoneId && x.Kind == Shortage).ToList();
        return relevant.Any(x => x.Status == "Pending")
            ? null : relevant.SingleOrDefault(x => x.Status == "Approved");
    }

    public async Task<FeatureResult<object>> ListAsync(long id, bool buyer, CancellationToken ct)
    {
        var contract = await repository.ContractAsync(id, ct);
        if (contract is null || !Owns(contract, buyer))
        {
            return Fail("NOT_FOUND", OfftakeWorkflowMessages.Missing);
        }

        var history = await repository.ScheduleHistoryAsync(id, ct);
        return FeatureResult<object>.Ok(ReadSchedule(history).Reverse());
    }

    public async Task<FeatureResult<object>> DecideAsync(
        long id, long requestId, OfftakeScheduleDecision input, CancellationToken ct)
    {
        if (!OfftakeContractRules.Text(input.Reason, 500))
        {
            return Fail("INVALID", OfftakeWorkflowMessages.RequiredReason);
        }

        await using var tx = await work.BeginAsync(ct);
        var existing = await repository.ContractAsync(id, ct);
        if (existing is null || !Owns(existing, true))
        {
            return Fail("NOT_FOUND", OfftakeWorkflowMessages.Missing);
        }

        await repository.LockContractAsync(id, ct);
        var contract = await repository.ContractAsync(id, ct, tracked: true);
        var rows = await repository.ScheduleHistoryAsync(id, ct);
        var proposed = ReadSchedule(rows).SingleOrDefault(r => r.Id == requestId);
        if (contract is null || proposed is null)
            return Fail("CONFLICT", OfftakeWorkflowMessages.Changed);

        var reschedule = proposed.Kind == Reschedule;
        var message = reschedule ? OfftakeWorkflowMessages.ScheduleDecision : OfftakeWorkflowMessages.ShortageDecision;
        if (proposed.Decision is { } recorded && recorded.Approve == input.Approve && recorded.Reason == input.Reason!.Trim())
            return FeatureResult<object>.Ok(new { message });
        if (contract.Status != "Active" || proposed.Status != "Pending")
            return Fail("CONFLICT", OfftakeWorkflowMessages.Changed);

        var version = contract.ContractVersions.Single(v => v.VersionNo == contract.CurrentVersionNo);
        var milestone = version.ContractMilestones.FirstOrDefault(x => x.ContractMilestoneId == proposed.MilestoneId);
        var now = clock.GetUtcNow().UtcDateTime;
        if (milestone?.DeliveryQuantity is not > 0 || milestone.FulfillmentStatus == "Delivered")
            return Fail("CONFLICT", OfftakeWorkflowMessages.Changed);
        if (input.Approve && (reschedule
            ? proposed.Quantity <= 0 || proposed.Quantity != milestone.DeliveryQuantity - milestone.DeliveredQuantity
                || proposed.Date < DateOnly.FromDateTime(now.AddHours(7))
                || proposed.Date < contract.ValidFrom || proposed.Date > contract.ValidUntil
            : !ValidShortage(milestone, proposed.Quantity)))
            return Fail("CONFLICT", OfftakeWorkflowMessages.Changed);

        var previous = milestone.DueDate;
        if (input.Approve && reschedule && proposed.Date is { } date)
            milestone.DueDate = date;

        var decision = new ScheduleOutcome(requestId, input.Approve, input.Reason!.Trim(),
            previous, milestone.DueDate);
        repository.RecordAction(new AuditLog
        {
            EntityType = "FarmerOfftakeContract",
            EntityId = id,
            PerformedByUserId = actor.UserId,
            Action = DecisionAction,
            NewValue = JsonSerializer.Serialize(decision),
            OccurredAt = now,
        });
        var outcome = input.Approve ? "Đã duyệt" : "Đã từ chối";
        var detail = reschedule ? $"Ngày giao áp dụng: {milestone.DueDate:dd/MM/yyyy}."
            : OfftakeWorkflowMessages.ProposalQuantity(proposed.Quantity,
                version.ContractLines.FirstOrDefault(x => x.ContractLineId == milestone.ContractLineId)?.UnitSnapshot);
        repository.Notify(OfftakeContractNotices.Create(contract, [contract.FarmerProfile.UserId],
            reschedule ? "MSG-OC-16" : "MSG-OC-33", $"schedule:{requestId}", now,
            $"{outcome}. {detail} Lý do: {decision.Reason}"));
        await work.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return FeatureResult<object>.Ok(new { message });
    }

    public async Task<FeatureResult<object>> ReturnDepositAsync(
        long id, OfftakeDepositReturn input, CancellationToken ct)
    {
        // UC-WB-05 AF4: any non-empty reason up to 500 characters is accepted.
        if (!OfftakeContractRules.Text(input.Reason, 500))
        {
            return Fail("INVALID", OfftakeWorkflowMessages.DepositReturnReason);
        }

        await using var tx = await work.BeginAsync(ct);
        var existing = await repository.ContractAsync(id, ct);
        if (existing is null || !Owns(existing, true))
        {
            return Fail("NOT_FOUND", OfftakeWorkflowMessages.Missing);
        }

        await repository.LockContractAsync(id, ct);
        var contract = await repository.ContractAsync(id, ct, tracked: true);
        var now = clock.GetUtcNow().UtcDateTime;
        var version = contract?.ContractVersions.SingleOrDefault(v => v.VersionNo == input.Version);
        if (contract is null || version is not { FarmerProposedDeposit: not null, VersionStatus: "Pending" }
            || (contract.Status != "Negotiating" || version.VersionNo != contract.CurrentVersionNo)
                && (contract.Status != "Active" || version.VersionNo <= contract.CurrentVersionNo)
            || OfftakeContractRules.Expired(version, now))
        {
            return Fail("CONFLICT", OfftakeWorkflowMessages.Changed);
        }

        if (version.DepositReturnReason != null)
        {
            return version.DepositReturnReason == input.Reason!.Trim()
                ? FeatureResult<object>.Ok(new { message = OfftakeWorkflowMessages.DepositReturned })
                : Fail("CONFLICT", OfftakeWorkflowMessages.Changed);
        }

        version.DepositReturnReason = input.Reason!.Trim();
        repository.RecordAction(new AuditLog
        {
            EntityType = "FarmerOfftakeContract",
            EntityId = id,
            PerformedByUserId = actor.UserId,
            Action = "DepositReturned",
            Reason = version.DepositReturnReason,
            OccurredAt = now,
        });
        repository.Notify(OfftakeContractNotices.Create(contract, [contract.FarmerProfile.UserId],
            "MSG-OC-15", $"deposit-return:{id}:{input.Version}", now, version.DepositReturnReason));
        await work.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return FeatureResult<object>.Ok(new { message = OfftakeWorkflowMessages.DepositReturned });
    }

    internal static IReadOnlyList<ScheduleEntry> ReadSchedule(IEnumerable<AuditLog> history)
    {
        var list = history.OrderBy(a => a.AuditLogId).ToList();
        var decisions = list.Where(a => a.Action == DecisionAction && a.NewValue != null)
            .Select(a => (a.AuditLogId, Decision: JsonSerializer.Deserialize<ScheduleOutcome>(a.NewValue!)))
            .Where(x => x.Decision != null).ToLookup(x => x.Decision!.RequestId);
        var applied = new HashSet<long>();
        foreach (var item in list.Where(a => a.Action == OfftakeContractRules.ShortageSettledAction && a.NewValue != null))
        {
            using var payload = JsonDocument.Parse(item.NewValue!);
            if (payload.RootElement.TryGetProperty("requestId", out var id) && id.TryGetInt64(out var requestId))
                applied.Add(requestId);
        }

        var results = new List<(ScheduleEntry Entry, long DecisionId)>();
        foreach (var item in list.Where(a => a.Action == "Delay" && a.NewValue != null))
        {
            using var payload = JsonDocument.Parse(item.NewValue!);
            if (!payload.RootElement.TryGetProperty("Input", out var input)
                || input.Deserialize<ContractDelayRequest>() is not { } request)
                continue;

            var (decisionId, decision) = decisions[item.AuditLogId].LastOrDefault();
            var kind = request.Kind == Shortage ? Shortage : Reschedule;
            var status = applied.Contains(item.AuditLogId) ? "Applied"
                : decision is null ? "Pending" : decision.Approve ? "Approved" : "Rejected";
            results.Add((new ScheduleEntry(item.AuditLogId, request.MilestoneId, kind,
                kind == Reschedule ? request.ProposedDate : null, request.Quantity, item.Reason, status, decision), decisionId));
        }

        var latestApproval = results.Where(x => x.Entry.Kind == Shortage && x.Entry.Decision?.Approve == true)
            .GroupBy(x => x.Entry.MilestoneId).ToDictionary(g => g.Key, g => g.Max(x => x.DecisionId));
        return results.Select(x => x.Entry.Kind == Shortage && x.Entry.Status == "Approved"
                && x.DecisionId < latestApproval[x.Entry.MilestoneId]
            ? x.Entry with { Status = "Superseded" } : x.Entry).ToList();
    }

    private bool Owns(B2bcontract contract, bool buyer) =>
        (buyer ? contract.WholesaleBuyerProfile.UserId : contract.FarmerProfile.UserId) == actor.UserId;

    private static FeatureResult<object> Fail(string code, string message) =>
        FeatureResult<object>.Fail(code, message);

    internal sealed record ScheduleEntry(
        long Id, long MilestoneId, string Kind, DateOnly? Date, decimal Quantity, string? Reason,
        string Status, ScheduleOutcome? Decision);

    internal sealed record ScheduleOutcome(
        long RequestId, bool Approve, string Reason, DateOnly PreviousDate, DateOnly EffectiveDate);
}
