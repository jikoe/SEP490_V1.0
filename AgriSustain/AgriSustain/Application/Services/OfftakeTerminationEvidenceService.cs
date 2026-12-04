using AgriSustain.Application.Common;
using AgriSustain.Application.Interfaces;
using AgriSustain.Domain.Entities;
using AgriSustain.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;

namespace AgriSustain.Application.Services;

public sealed record TerminationEvidenceInput(
    string? Note, string? Party, DateTimeOffset? Deadline, long? ResponseToId, string? FileUrl);

public sealed class OfftakeTerminationEvidenceService(
    OfftakeReviewRepository repository,
    IUseCaseUnitOfWork work,
    ICurrentActor actor,
    IFarmerComplaintFiles files,
    TimeProvider clock)
{
    public async Task<FeatureResult<object>> ReadAsync(long id, CancellationToken ct)
    {
        if (!await repository.ActivePartyAsync(actor.UserId, ct))
        {
            return Fail("FORBIDDEN", OfftakeWorkflowMessages.Forbidden);
        }

        var request = await repository.FindAsync(id, false, ct);
        if (request is null || Party(request.B2bcontract) is null)
        {
            return Fail("NOT_FOUND", OfftakeWorkflowMessages.Missing);
        }

        var rows = await repository.EvidenceEntriesAsync(id, ct);
        return FeatureResult<object>.Ok(new
        {
            id,
            request.Reason,
            hasInitialEvidence = !string.IsNullOrWhiteSpace(request.EvidenceUrl),
            party = Party(request.B2bcontract),
            request.DecisionReason,
            status = PendingEvidence(rows, Now) && OfftakeTermination.IsOpen(request)
                ? "WaitingEvidence" : request.RequestStatus,
            entries = Describe(rows, request.B2bcontract),
        });
    }

    public async Task<string?> FileAsync(long id, long entryId, CancellationToken ct)
    {
        if (!await repository.ActivePartyAsync(actor.UserId, ct))
        {
            return null;
        }

        var term = await repository.FindAsync(id, false, ct);
        if (term is null || Party(term.B2bcontract) is null)
        {
            return null;
        }

        if (entryId == 0 && term.EvidenceUrl is { Length: > 0 } initial)
        {
            return files.Resolve(term.RequestedByUserId, initial);
        }

        var rows = await repository.EvidenceEntriesAsync(id, ct);
        var entry = rows.Find(x => x.OfftakeTerminationEvidenceId == entryId);
        return entry?.FileUrl is { Length: > 0 } file ? files.Resolve(entry.UserId, file) : null;
    }

    public async Task<FeatureResult<object>> SaveAsync(
        long id, TerminationEvidenceInput input, bool support, CancellationToken ct)
    {
        if (!OfftakeContractRules.Text(input.Note, 1000))
        {
            return Fail("INVALID", OfftakeWorkflowMessages.Invalid);
        }

        if (support ? !await repository.CanReviewAsync(actor.UserId, ct)
            : !await repository.ActivePartyAsync(actor.UserId, ct))
        {
            return Fail("FORBIDDEN", OfftakeWorkflowMessages.Forbidden);
        }

        var now = Now;
        if (support && (input.Party is not ("Farmer" or "WholesaleBuyer")
            || input.Deadline is null || input.Deadline.Value.UtcDateTime <= now))
        {
            return Fail("INVALID", OfftakeWorkflowMessages.Invalid);
        }

        var file = input.FileUrl;
        if (!support && (string.IsNullOrWhiteSpace(file) || file.Length > 500
            || !await files.IsValidOwnedAsync(actor.UserId, file, ct)))
        {
            return Fail("INVALID", OfftakeReviewMessages.MissingEvidence);
        }

        await using var tx = await work.BeginAsync(ct);
        var contractId = await repository.Requests().Where(x => x.ContractTerminationRequestId == id)
            .Select(x => (long?)x.B2bcontractId).SingleOrDefaultAsync(ct);
        if (contractId is null)
        {
            return Fail("NOT_FOUND", OfftakeWorkflowMessages.Missing);
        }

        await repository.LockContractAsync(contractId.Value, ct);
        var request = await repository.FindAsync(id, true, ct);
        if (request is null || !support && Party(request.B2bcontract) is null)
        {
            return Fail("NOT_FOUND", OfftakeWorkflowMessages.Missing);
        }

        if (!OfftakeTermination.IsOpen(request) || !OfftakeTermination.Eligible(request.B2bcontract)
            || !await repository.IsLatestAsync(contractId.Value, id, ct))
        {
            return Fail("CONFLICT", OfftakeWorkflowMessages.Changed);
        }

        var rows = await repository.EvidenceEntriesAsync(id, ct);
        if (!support && input.ResponseToId is { } responseTo
            && (!rows.Any(r => r.OfftakeTerminationEvidenceId == responseTo
                && r.RequestedParty == Party(request.B2bcontract)
                && r.DueAt > now)
                || rows.Any(r => r.ResponseToId == responseTo)))
        {
            return Fail("CONFLICT", OfftakeWorkflowMessages.Changed);
        }

        var item = new OfftakeTerminationEvidence
        {
            ContractTerminationRequestId = id,
            UserId = actor.UserId,
            RequestedParty = support ? input.Party : null,
            DueAt = support ? input.Deadline?.UtcDateTime : null,
            ResponseToId = support ? null : input.ResponseToId,
            Note = input.Note!.Trim(),
            FileUrl = support ? null : file,
            CreatedAt = now,
        };
        repository.AddEvidence(item);
        await work.SaveChangesAsync(ct);
        var contract = request.B2bcontract;
        IEnumerable<long> recipients = support
            ? new[] { item.RequestedParty == "Farmer"
                ? contract.FarmerProfile.UserId : contract.WholesaleBuyerProfile.UserId }
            : await repository.SupportUsersAsync(ct);
        var detail = support ? $"TERM-{id}. {item.Note} · {item.DueAt!.Value.AddHours(7):dd/MM/yyyy HH:mm}."
            : $"TERM-{id}.";
        repository.Notify(OfftakeContractNotices.Create(contract, recipients,
            support ? "MSG-OC-17" : "MSG-OC-18", $"termination-evidence:{item.OfftakeTerminationEvidenceId}",
            now, detail));
        await work.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return FeatureResult<object>.Ok(new
        {
            message = support ? OfftakeWorkflowMessages.EvidenceRequested
                : OfftakeWorkflowMessages.EvidenceReceived,
        });
    }

    public static bool PendingEvidence(IReadOnlyList<OfftakeTerminationEvidence> entries, DateTime now) =>
        entries.Any(e => e.DueAt > now && !entries.Any(x => x.ResponseToId == e.OfftakeTerminationEvidenceId));

    public static object Describe(
        IReadOnlyList<OfftakeTerminationEvidence> entries, B2bcontract contract) =>
        entries.Select(x => new
        {
            id = x.OfftakeTerminationEvidenceId,
            party = x.RequestedParty ?? (x.UserId == contract.FarmerProfile.UserId
                ? "Farmer" : "WholesaleBuyer"),
            x.RequestedParty,
            x.DueAt,
            x.Note,
            x.CreatedAt,
            x.ResponseToId,
            hasFile = x.FileUrl is not null,
            answered = entries.Any(y => y.ResponseToId == x.OfftakeTerminationEvidenceId),
        });

    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    private string? Party(B2bcontract c) => actor.UserId == c.FarmerProfile.UserId ? "Farmer"
        : actor.UserId == c.WholesaleBuyerProfile.UserId ? "WholesaleBuyer" : null;

    private static FeatureResult<object> Fail(string code, string message) =>
        FeatureResult<object>.Fail(code, message);
}
