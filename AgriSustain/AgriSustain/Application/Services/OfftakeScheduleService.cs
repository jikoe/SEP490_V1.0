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

    public async Task<FeatureResult<object>> ListAsync(long id, bool buyer, CancellationToken ct)
    {
        var contract = await repository.ContractAsync(id, ct);
        if (contract is null || !Owns(contract, buyer))
        {
            return Fail("NOT_FOUND", OfftakeWorkflowMessages.Missing);
        }

        if (buyer)
        {
            var buyerHistory = await repository.BuyerDeliveryProposalHistoryAsync(id, ct);
            return FeatureResult<object>.Ok(OfftakeDeliveryProposals.Read(buyerHistory));
        }
        var history = await repository.ScheduleHistoryAsync(id, ct);
        return FeatureResult<object>.Ok(ReadSchedule(history).Reverse());
    }

    public async Task<FeatureResult<object>> DecideAsync(
        long id, long requestId, OfftakeScheduleDecision input, CancellationToken ct)
    {
        if (!OfftakeContractRules.Text(input.Reason, 500))
        {
            return Fail("INVALID", OfftakeWorkflowMessages.Invalid);
        }

        await using var tx = await work.BeginAsync(ct);
        var existing = await repository.ContractAsync(id, ct);
        if (existing is null || !Owns(existing, true))
        {
            return Fail("NOT_FOUND", OfftakeWorkflowMessages.Missing);
        }

        await repository.LockContractAsync(id, ct);
        var contract = await repository.ContractAsync(id, ct, tracked: true);
        if (contract is null || !Owns(contract, true))
        {
            return Fail("NOT_FOUND", OfftakeWorkflowMessages.Missing);
        }
        var rows = await repository.BuyerDeliveryProposalHistoryAsync(id, ct);
        var proposed = OfftakeDeliveryProposals.Read(rows).SingleOrDefault(r => r.Id == requestId);
        var reason = input.Reason!.Trim();
        if (proposed?.Decision is { } prior)
        {
            return prior.Approve == input.Approve && prior.Reason == reason
                ? FeatureResult<object>.Ok(new { message = DecisionMessage(proposed.ProposalType, input.Approve) })
                : Fail("CONFLICT", OfftakeWorkflowMessages.Changed);
        }
        if (contract.Status != "Active" || proposed?.Status != "Pending")
        {
            return Fail("CONFLICT", OfftakeWorkflowMessages.Changed);
        }

        var milestone = contract.ContractVersions.SingleOrDefault(v => v.VersionNo == contract.CurrentVersionNo)
            ?.ContractMilestones.FirstOrDefault(x => x.ContractMilestoneId == proposed.MilestoneId);
        var now = clock.GetUtcNow().UtcDateTime;
        if (milestone?.DeliveryQuantity is not > 0 || milestone.MilestoneType != "DeliveryAndPayment")
        {
            return Fail("CONFLICT", OfftakeWorkflowMessages.Changed);
        }

        bool shortage = proposed.ProposalType == OfftakeDeliveryProposals.ShortageType;
        if (input.Approve && milestone.FulfillmentStatus == "Delivered")
            return Fail("CONFLICT", OfftakeWorkflowMessages.Changed);

        var previous = milestone.DueDate;
        if (input.Approve)
        {
            if (shortage)
            {
                if (proposed.Quantity >= milestone.DeliveryQuantity.Value || proposed.Quantity < milestone.AcceptedQuantity)
                    return Fail("CONFLICT", OfftakeWorkflowMessages.ShortageQuantityChanged);
            }
            else
            {
                if (proposed.Date is not { } date
                    || milestone.DeliveredQuantity >= milestone.DeliveryQuantity.Value
                    || proposed.Quantity != milestone.DeliveryQuantity.Value - milestone.DeliveredQuantity
                    || date < DateOnly.FromDateTime(now.AddHours(7))
                    || date < contract.ValidFrom || date > contract.ValidUntil)
                    return Fail("CONFLICT", OfftakeWorkflowMessages.Changed);

                milestone.DueDate = date;
            }
        }

        var decision = new ScheduleOutcome(requestId, input.Approve, reason,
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
        repository.Notify(OfftakeContractNotices.Create(contract, [contract.FarmerProfile.UserId],
            shortage ? "MSG-OC-SHORTAGE-DECISION" : "MSG-OC-16", $"schedule:{requestId}", now,
            shortage
                ? $"{DecisionMessage(proposed.ProposalType, input.Approve)} Số lượng đề nghị: {proposed.Quantity:0.###}. {reason}"
                : $"{(input.Approve ? "Đã chấp thuận đổi lịch" : "Đã từ chối đổi lịch")}. {milestone.DueDate:dd/MM/yyyy}. {reason}"));
        await work.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return FeatureResult<object>.Ok(new { message = DecisionMessage(proposed.ProposalType, input.Approve) });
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
        var list = history.ToList();
        var decisions = list.Where(a => a.Action == DecisionAction)
            .Select(a => JsonSerializer.Deserialize<ScheduleOutcome>(a.NewValue!))
            .Where(d => d != null).Cast<ScheduleOutcome>().ToLookup(d => d.RequestId);
        var results = new List<ScheduleEntry>();
        foreach (var item in list.Where(a => a.Action == "Delay" && a.NewValue != null))
        {
            using var payload = JsonDocument.Parse(item.NewValue!);
            if (!payload.RootElement.TryGetProperty("Input", out var input)
                || input.Deserialize<ContractDelayRequest>() is not { } request)
            {
                continue;
            }

            var decision = decisions[item.AuditLogId].FirstOrDefault();
            results.Add(new ScheduleEntry(item.AuditLogId, request.MilestoneId,
                request.ProposedDate, request.Quantity, item.Reason,
                decision is null ? "Pending" : decision.Approve ? "Approved" : "Rejected", decision));
        }

        return results;
    }

    private bool Owns(B2bcontract contract, bool buyer) =>
        (buyer ? contract.WholesaleBuyerProfile.UserId : contract.FarmerProfile.UserId) == actor.UserId;

    private static string DecisionMessage(string type, bool approved) =>
        type != OfftakeDeliveryProposals.ShortageType ? OfftakeWorkflowMessages.ScheduleDecision
        : approved ? OfftakeWorkflowMessages.ShortageApproved : OfftakeWorkflowMessages.ShortageRejected;

    private static FeatureResult<object> Fail(string code, string message) =>
        FeatureResult<object>.Fail(code, message);

    internal sealed record ScheduleEntry(
        long Id, long MilestoneId, DateOnly Date, decimal Quantity, string? Reason,
        string Status, ScheduleOutcome? Decision);

    internal sealed record ScheduleOutcome(
        long RequestId, bool Approve, string Reason, DateOnly PreviousDate, DateOnly EffectiveDate);
}
