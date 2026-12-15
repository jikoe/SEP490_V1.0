using System.Text.Json;
using System.Text.RegularExpressions;
using AgriSustain.Application.Common;
using AgriSustain.Application.DTOs.Payouts;
using AgriSustain.Application.Interfaces;
using AgriSustain.Domain.Entities;
using AgriSustain.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;

namespace AgriSustain.Application.Services;

public sealed class OfftakeDepositRefundService(
    OfftakeDepositRefundRepository repository,
    OfftakeReviewRepository contracts,
    IUseCaseUnitOfWork work,
    ICurrentActor actor,
    IPayoutGateway gateway,
    TimeProvider clock,
    FarmerOfftakeContractService? completion = null)
{
    private const string OpenAction = "OpenRefundQr";
    private const string AccountAction = "ConfirmRefundAccount";

    /// <summary>
    /// UC-FIN-10 list. Finance sees every ticket; a contract party sees only the tickets it is the beneficiary of:
    /// the WholesaleBuyer its deposit refunds, the Farmer its deposit payouts after a buyer termination.
    /// </summary>
    public async Task<FeatureResult<object>> ListAsync(
        string viewer,
        string? keyword,
        string? status,
        int page,
        CancellationToken ct,
        long? contractId = null)
    {
        if (viewer is not ("FinanceStaff" or "WholesaleBuyer" or "Farmer")
            || !await repository.ActiveAsync(actor.UserId, viewer, ct))
        {
            return Fail("FORBIDDEN", OfftakeWorkflowMessages.Forbidden);
        }

        var query = repository.Requests().AsNoTracking();
        var payout = RefundTransaction.FarmerPayoutKeyPrefix;
        if (viewer == "WholesaleBuyer")
        {
            query = query.Where(x => !x.RequestKey.StartsWith(payout)
                && x.PaymentTransaction.B2bcontract!.WholesaleBuyerProfile.UserId == actor.UserId);
        }
        else if (viewer == "Farmer")
        {
            query = query.Where(x => x.RequestKey.StartsWith(payout)
                && x.PaymentTransaction.B2bcontract!.FarmerProfile.UserId == actor.UserId);
        }

        var finance = viewer == "FinanceStaff";

        if (contractId.HasValue)
        {
            query = query.Where(x => x.PaymentTransaction.B2bcontractId == contractId);
        }

        if (!string.IsNullOrWhiteSpace(keyword))
        {
            var search = keyword.Trim();
            query = query.Where(x => x.RefundCode.Contains(search)
                || x.PaymentTransaction.B2bcontract!.ContractNumber.Contains(search));
        }

        if (status is "Pending" or "Processing" or "Completed" or "NeedsReconciliation" or "Failed")
        {
            query = query.Where(x => x.RefundStatus == status);
        }

        const int pageSize = 20;
        var total = await query.CountAsync(ct);
        page = Math.Clamp(page, 1, Math.Max(1, (total + pageSize - 1) / pageSize));
        var pageIds = await query.OrderByDescending(x => x.RefundTransactionId)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(x => x.RefundTransactionId)
            .ToListAsync(ct);
        var loaded = pageIds.Count == 0
            ? []
            : await repository.Details().AsNoTrackingWithIdentityResolution()
                .Where(x => pageIds.Contains(x.RefundTransactionId))
                .ToListAsync(ct);
        var byId = loaded.ToDictionary(x => x.RefundTransactionId);
        var now = Now;
        var rows = pageIds.Where(byId.ContainsKey).Select(id =>
        {
            var x = byId[id];
            var contract = x.PaymentTransaction.B2bcontract!;
            var accountConfirmed = x.HasReceivingAccount && x.ReceiverAccountProvidedAt.HasValue;
            var fundsAvailable = FundsAvailable(x);
            var createdAt = AsUtc(x.OfftakeCreatedAtUtc);
            var accountConfirmationDueAt = x.RefundStatus == RefundTransaction.StatusPending && !accountConfirmed
                ? createdAt?.Add(OfftakeContractRules.AccountConfirmationReminderWindow) : null;
            var accountReminderOverdue = accountConfirmationDueAt is DateTime due && due <= now;
            var accountConfirmedAt = AsUtc(x.ReceiverAccountProvidedAt);
            var processingSlaDueAt = x.SettlementReadyAtUtc is DateTime provided
                && (!x.IsPending || fundsAvailable)
                && x.RefundStatus is RefundTransaction.StatusPending or RefundTransaction.StatusProcessing or RefundTransaction.StatusNeedsReconciliation
                ? (DateTime?)OfftakeContractRules.AddWorkingDaysEndUtc(provided, OfftakeContractRules.FinanceRefundSlaWorkingDays) : null;
            var isProcessingSlaOverdue = processingSlaDueAt is DateTime sla && sla <= now;
            return new
            {
                id = x.RefundTransactionId,
                code = x.RefundCode,
                contractId = x.PaymentTransaction.B2bcontractId,
                contractNumber = contract.ContractNumber,
                buyer = contract.WholesaleBuyerProfile.CompanyName,
                farmer = contract.FarmerProfile.FarmName,
                beneficiary = x.PaysFarmer ? "Farmer" : "WholesaleBuyer",
                x.Amount,
                status = x.RefundStatus,
                accountConfirmed,
                createdAt,
                accountConfirmationDueAt,
                accountReminderOverdue,
                accountConfirmedAt,
                processingSlaDueAt,
                isProcessingSlaOverdue,
                capabilities = Capabilities(finance, x.RefundStatus, accountConfirmed, fundsAvailable),
            };
        });
        return FeatureResult<object>.Ok(new { items = rows, total, page, pageSize });
    }

    public async Task<FeatureResult<object>> UnappliedAsync(CancellationToken ct)
    {
        if (!await AllowedAsync(false, ct))
        {
            return Fail("FORBIDDEN", OfftakeWorkflowMessages.Forbidden);
        }

        var rows = await repository.UnappliedDeposits().AsNoTracking()
            .OrderByDescending(x => x.RequestedAt).Take(100)
            .Select(x => new
            {
                id = x.PaymentTransactionId,
                contractNumber = x.B2bcontract!.ContractNumber,
                x.TransactionCode,
                x.ProviderTransactionReference,
                x.Amount,
                x.PaidAt,
            }).ToListAsync(ct);
        return FeatureResult<object>.Ok(rows);
    }

    public async Task<FeatureResult<object>> ConfirmUnappliedAsync(
        long id, string? note, CancellationToken ct)
    {
        if (!await AllowedAsync(false, ct))
        {
            return Fail("FORBIDDEN", OfftakeWorkflowMessages.Forbidden);
        }

        if (!OfftakeContractRules.Text(note, 500))
        {
            return Fail("INVALID", OfftakeWorkflowMessages.Invalid);
        }

        await using var tx = await work.BeginAsync(ct);
        var contractId = await repository.UnappliedDeposits()
            .Where(x => x.PaymentTransactionId == id)
            .Select(x => x.B2bcontractId).SingleOrDefaultAsync(ct);
        if (!contractId.HasValue)
        {
            return Fail("CONFLICT", OfftakeWorkflowMessages.Changed);
        }

        await contracts.LockContractAsync(contractId.Value, ct);
        var contract = await repository.RefundBasisAsync(contractId.Value, ct);
        var credit = contract?.PaymentTransactions.SingleOrDefault(x => x.PaymentTransactionId == id);
        if (contract is not { Status: "Cancelled", CancellationReason: "DepositOverdue" or "BuyerCancelled" }
            || credit is not { PaymentStatus: "Unmatched" or "AmountMismatch" }
            || credit.Amount <= 0 || decimal.Truncate(credit.Amount) != credit.Amount)
        {
            return Fail("CONFLICT", OfftakeWorkflowMessages.Changed);
        }

        credit.PaymentStatus = "Success";
        var now = Now;
        credit.ReconciledAt = now;
        var refunds = OfftakeTermination.QueueOverdueRefunds(contract, note!.Trim(), now)
            .Where(r => r.PaymentTransaction == credit).ToList();
        if (refunds.Count == 0)
        {
            return Fail("CONFLICT", OfftakeWorkflowMessages.Changed);
        }

        repository.Queue(refunds);
        repository.Notify(OfftakeContractNotices.Create(contract,
            await repository.FinanceUsersAsync(ct), "MSG-OC-14", $"late-deposit-refund:{id}", now));
        repository.Notify(OfftakeContractNotices.Create(contract,
            [contract.WholesaleBuyerProfile.UserId], "MSG-OC-19", $"late-deposit-account:{id}", now));
        await work.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return FeatureResult<object>.Ok(new { message = OfftakeWorkflowMessages.RefundReady });
    }

    public async Task<FeatureResult<object>> DetailAsync(long id, CancellationToken ct)
    {
        if (!await AllowedAsync(false, ct))
        {
            return Fail("FORBIDDEN", OfftakeWorkflowMessages.Forbidden);
        }

        var refund = await repository.Details().AsNoTrackingWithIdentityResolution()
            .SingleOrDefaultAsync(x => x.RefundTransactionId == id, ct);
        if (refund is null)
        {
            return Fail("NOT_FOUND", OfftakeWorkflowMessages.Missing);
        }

        var history = await repository.HistoryAsync(id, ct);
        var payment = refund.PaymentTransaction;
        var contract = payment.B2bcontract!;
        var accountConfirmed = refund.HasReceivingAccount && refund.ReceiverAccountProvidedAt.HasValue;
        var fundsAvailable = FundsAvailable(refund);
        var now = Now;
        var createdAt = AsUtc(refund.OfftakeCreatedAtUtc);
        var accountConfirmationDueAt = refund.RefundStatus == RefundTransaction.StatusPending && !accountConfirmed
            ? createdAt?.Add(OfftakeContractRules.AccountConfirmationReminderWindow) : null;
        var accountReminderOverdue = accountConfirmationDueAt is DateTime due && due <= now;
        var accountConfirmedAt = refund.ReceiverAccountProvidedAt is DateTime confirmed
            ? (DateTime?)DateTime.SpecifyKind(confirmed, DateTimeKind.Utc) : null;
        var processingSlaDueAt = refund.SettlementReadyAtUtc is DateTime provided
            && (!refund.IsPending || fundsAvailable)
            && refund.RefundStatus is RefundTransaction.StatusPending or RefundTransaction.StatusProcessing or RefundTransaction.StatusNeedsReconciliation
            ? (DateTime?)OfftakeContractRules.AddWorkingDaysEndUtc(provided, OfftakeContractRules.FinanceRefundSlaWorkingDays) : null;
        var isProcessingSlaOverdue = processingSlaDueAt is DateTime sla && sla <= now;
        // UC-FIN-10: reopening a ticket that waits for the bank result shows the QR saved when it was opened,
        // with the same unique reference; a new reference is never generated here.
        var transfer = refund.AwaitsTransferResult
            && history.LastOrDefault(x => x.Action == OpenAction)?.NewValue is { } saved
            ? JsonSerializer.Deserialize<PayoutTransferPlan>(saved) : null;
        return FeatureResult<object>.Ok(new
        {
            id,
            code = refund.RefundCode,
            status = refund.RefundStatus,
            contract.ContractNumber,
            buyer = contract.WholesaleBuyerProfile.CompanyName,
            farmer = contract.FarmerProfile.FarmName,
            beneficiary = refund.PaysFarmer ? "Farmer" : "WholesaleBuyer",
            beneficiaryName = refund.PaysFarmer ? contract.FarmerProfile.FarmName
                : contract.WholesaleBuyerProfile.CompanyName,
            source = refund.PaysFarmer ? "FarmerPayout"
                : refund.ContractTerminationRequestId.HasValue ? "Termination"
                : refund.RefundCode.StartsWith("OFS-", StringComparison.Ordinal) ? "ShortageSurplus"
                : contract.CancellationReason == "BuyerCancelled" ? "Cancellation" : "Overdue",
            refund.Reason,
            refund.Amount,
            captured = payment.Amount,
            applied = payment.ContractDepositAllocations
                .Sum(x => x.PaymentInvoiceAllocations.Sum(a => a.Amount)),
            reserved = payment.RefundTransactions
                .Where(x => x.RefundTransactionId != id && x.ReservesPayment)
                .Sum(x => x.Amount),
            refund.ReceiverBankCode,
            account = RefundTransaction.Mask(refund.ReceiverAccountNumber),
            refund.ReceiverAccountHolder,
            accountConfirmed,
            createdAt,
            accountConfirmationDueAt,
            accountReminderOverdue,
            accountConfirmedAt,
            processingSlaDueAt,
            isProcessingSlaOverdue,
            refund.GatewayReference,
            transfer,
            capabilities = Capabilities(true, refund.RefundStatus, accountConfirmed, fundsAvailable),
            history = history.Select(x => new { x.Action, x.OccurredAt }),
        });
    }

    public async Task<FeatureResult<object>> ConfirmAccountAsync(long id, CancellationToken ct)
    {
        if (!await repository.ActiveAsync(actor.UserId, "WholesaleBuyer", ct)
            && !await repository.ActiveAsync(actor.UserId, "Farmer", ct))
        {
            return Fail("FORBIDDEN", OfftakeWorkflowMessages.Forbidden);
        }

        await using var tx = await work.BeginAsync(ct);
        var refund = await LockAsync(id, ct);
        var contract = refund?.PaymentTransaction.B2bcontract;
        // UC-FIN-10: only the beneficiary of the ticket can see and confirm the receiving account.
        var beneficiary = refund is null || contract is null ? 0
            : refund.PaysFarmer ? contract.FarmerProfile.UserId : contract.WholesaleBuyerProfile.UserId;
        if (refund is null || beneficiary != actor.UserId)
        {
            return Fail("NOT_FOUND", OfftakeWorkflowMessages.Missing);
        }

        if (refund.RefundStatus != RefundTransaction.StatusPending)
        {
            return Fail("CONFLICT", OfftakeWorkflowMessages.Changed);
        }

        var bank = await repository.DefaultBankAsync(actor.UserId, ct);
        if (bank is null || bank.AccountNumber.Length is < 6 or > 19
            || !bank.AccountNumber.All(char.IsAsciiDigit))
        {
            return Fail("INVALID", OfftakeWorkflowMessages.AccountRequired);
        }

        refund.ReceiverBankCode = bank.BankCode;
        refund.ReceiverAccountNumber = bank.AccountNumber;
        refund.ReceiverAccountHolder = bank.AccountHolder;
        var confirmedAt = Now;
        refund.ReceiverAccountProvidedAt ??= confirmedAt;
        if (FundsAvailable(refund))
            refund.SettlementReadyAtUtc ??= confirmedAt;
        Record(id, AccountAction, null);
        await work.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return FeatureResult<object>.Ok(new { message = OfftakeWorkflowMessages.AccountConfirmed });
    }

    public async Task<FeatureResult<object>> OpenQrAsync(long id, CancellationToken ct)
    {
        if (!await AllowedAsync(false, ct))
        {
            return Fail("FORBIDDEN", OfftakeWorkflowMessages.Forbidden);
        }

        await using var tx = await work.BeginAsync(ct);
        var refund = await LockAsync(id, ct);
        if (refund is null)
        {
            return Fail("NOT_FOUND", OfftakeWorkflowMessages.Missing);
        }

        if (refund.AwaitsTransferResult)
        {
            return Fail("CONFLICT", OfftakeWorkflowMessages.AwaitingTransfer);
        }

        if (refund.RefundStatus != RefundTransaction.StatusPending)
        {
            return Fail("CONFLICT", OfftakeWorkflowMessages.Changed);
        }

        if (!refund.HasReceivingAccount || !refund.ReceiverAccountProvidedAt.HasValue)
        {
            return Fail("INVALID", OfftakeWorkflowMessages.AccountRequired);
        }

        if (!FundsAvailable(refund))
            return Fail("CONFLICT", OfftakeWorkflowMessages.Changed);
        refund.SettlementReadyAtUtc ??= Now;

        var plan = gateway.CreateQr(new FarmerPayout
        {
            PayoutCode = OperationKey(id),
            RecipientAccountNumber = refund.ReceiverAccountNumber,
            RecipientBankCode = refund.ReceiverBankCode,
            NetAmount = refund.Amount,
        });
        if (plan is null)
        {
            return Fail("CONFLICT", OfftakeWorkflowMessages.GatewayUnavailable);
        }

        plan = plan with { OpenedAt = Now };
        refund.StartTransfer();
        Record(id, OpenAction, plan);
        await work.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return FeatureResult<object>.Ok(plan);
    }

    public async Task<FeatureResult<object>> CheckAsync(long id, CancellationToken ct)
    {
        if (!await AllowedAsync(false, ct))
        {
            return Fail("FORBIDDEN", OfftakeWorkflowMessages.Forbidden);
        }

        var opening = (await repository.HistoryAsync(id, ct))
            .LastOrDefault(x => x.Action == OpenAction);
        if (opening?.NewValue is not { } json
            || JsonSerializer.Deserialize<PayoutTransferPlan>(json) is not { } plan)
        {
            return Fail("CONFLICT", OfftakeWorkflowMessages.Changed);
        }

        var observed = await gateway.GetTransferStatusAsync(plan, ct);
        return await ApplyObservedAsync(id, plan, observed, actor.UserId, ct);
    }

    public async Task<bool> RecordOutgoingAsync(PayoutOutgoingTransfer transfer, CancellationToken ct)
    {
        var operation = Regex.Match(transfer.Content,
            @"(?<![A-Za-z0-9])OCR(?<id>[0-9]+)(?![A-Za-z0-9])",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (!operation.Success || !long.TryParse(operation.Groups["id"].Value, out var refundId))
        {
            return false;
        }

        if (!await repository.Requests().AnyAsync(r => r.RefundTransactionId == refundId, ct))
        {
            return false;
        }

        var opening = (await repository.HistoryAsync(refundId, ct))
            .LastOrDefault(x => x.Action == OpenAction);
        if (opening?.NewValue is { } json && opening.PerformedByUserId is { } financeUserId
            && JsonSerializer.Deserialize<PayoutTransferPlan>(json) is { } plan)
        {
            await ApplyObservedAsync(refundId, plan, new([transfer], true, null), financeUserId, ct);
        }

        return true;
    }

    private async Task<FeatureResult<object>> ApplyObservedAsync(
        long id, PayoutTransferPlan plan, PayoutGatewayLookup observed, long financeUserId,
        CancellationToken ct)
    {
        var matching = observed.Transfers.Where(t =>
            t.Amount == plan.Amount
            && t.At >= plan.OpenedAt.AddSeconds(-1)
            && FarmerPayoutRules.Digits(t.SourceAccountNumber) == plan.SourceAccountNumber
            && FarmerPayoutRules.SameBank(t.Gateway, plan.SourceBankCode)
            && Regex.IsMatch(t.Content,
                @"(?<![A-Za-z0-9-])" + Regex.Escape(plan.OperationKey) + @"(?![A-Za-z0-9-])",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)).Take(2).ToList();

        await using var tx = await work.BeginAsync(ct);
        var refund = await LockAsync(id, ct);
        if (refund is null)
        {
            return Fail("NOT_FOUND", OfftakeWorkflowMessages.Missing);
        }

        if (refund.RefundStatus == RefundTransaction.StatusCompleted)
        {
            return FeatureResult<object>.Ok(new { message = OfftakeWorkflowMessages.Refunded });
        }

        if (!refund.AwaitsTransferResult || OperationKey(id) != plan.OperationKey)
        {
            return Fail("CONFLICT", OfftakeWorkflowMessages.Changed);
        }

        if (!observed.LookupAvailable || matching.Count != 1)
        {
            if (refund.RefundStatus == RefundTransaction.StatusProcessing)
            {
                refund.MarkNeedsReconciliation();
                Record(id, "NeedsReconciliation", null, financeUserId: financeUserId);
                await work.SaveChangesAsync(ct);
            }

            await tx.CommitAsync(ct);
            return FeatureResult<object>.Ok(new { message = OfftakeWorkflowMessages.AwaitingTransfer });
        }

        var debit = matching[0];
        var trace = FarmerPayoutRules.Hash("sepay-out:" + debit.EventId);
        var reference = string.IsNullOrWhiteSpace(debit.BankReference)
            ? debit.EventId
            : debit.BankReference.Trim();
        if (reference.Length > 100 || await repository.UsedDebitAsync(trace, ct)
            || await repository.UsedBankReferenceAsync(reference, id, ct))
        {
            return Fail("CONFLICT", OfftakeWorkflowMessages.AwaitingTransfer);
        }

        refund.Complete(financeUserId, "BankTransfer", reference, Now);
        Record(id, "RefundVerified", new { debit.EventId, reference }, trace, financeUserId);
        var contract = refund.PaymentTransaction.B2bcontract!;
        repository.Notify(OfftakeContractNotices.Create(contract,
            [contract.FarmerProfile.UserId, contract.WholesaleBuyerProfile.UserId],
            "MSG-OC-20", $"refund-verified:{id}", Now, refund.RefundCode));
        await work.SaveChangesAsync(ct);
        if (!refund.PaysFarmer && contract.Status == "Active" && completion is not null)
        {
            await completion.CompleteAfterPaymentAsync(
                contract.FarmerProfile.UserId, contract.B2bcontractId, financeUserId, Now, ct);
            await work.SaveChangesAsync(ct);
        }
        await tx.CommitAsync(ct);

        return FeatureResult<object>.Ok(new { message = OfftakeWorkflowMessages.Refunded });
    }

    private async Task<RefundTransaction?> LockAsync(long id, CancellationToken ct)
    {
        var contractId = await repository.Requests().Where(x => x.RefundTransactionId == id)
            .Select(x => x.PaymentTransaction.B2bcontractId).SingleOrDefaultAsync(ct);
        if (!contractId.HasValue)
        {
            return null;
        }

        await contracts.LockContractAsync(contractId.Value, ct);
        return await repository.Details().SingleOrDefaultAsync(x => x.RefundTransactionId == id, ct);
    }

    private Task<bool> AllowedAsync(bool buyer, CancellationToken ct) =>
        repository.ActiveAsync(actor.UserId, buyer ? "WholesaleBuyer" : "FinanceStaff", ct);

    /// <summary>UC-FIN-10: which actions the caller may take on a ticket; the UI shows buttons from this only.</summary>
    private static object Capabilities(bool finance, string status, bool accountConfirmed, bool fundsAvailable) => new
    {
        confirmRefundAccount = !finance && status == RefundTransaction.StatusPending && !accountConfirmed,
        openRefundQr = finance && status == RefundTransaction.StatusPending && accountConfirmed && fundsAvailable,
        viewRefundQr = finance
            && status is RefundTransaction.StatusProcessing or RefundTransaction.StatusNeedsReconciliation,
        checkTransfer = finance
            && status is RefundTransaction.StatusProcessing or RefundTransaction.StatusNeedsReconciliation,
    };

    private static DateTime? AsUtc(DateTime? value) =>
        value.HasValue ? DateTime.SpecifyKind(value.Value, DateTimeKind.Utc) : null;

    // Use the same financial checks at account confirmation, in the worker and at QR opening.
    internal static bool FundsAvailable(RefundTransaction refund)
    {
        var payment = refund.PaymentTransaction;
        var applied = payment.ContractDepositAllocations
            .Sum(a => a.PaymentInvoiceAllocations.Sum(x => x.Amount));
        return OfftakeContractRules.Verified(payment.PaymentStatus) && payment.PaidAt.HasValue
            && payment.PaymentPurpose.Contains("Deposit", StringComparison.OrdinalIgnoreCase)
            && payment.RefundTransactions.Where(x => x.ReservesPayment).Sum(x => x.Amount) + applied <= payment.Amount;
    }

    private static string OperationKey(long id) => $"OCR{id}";

    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    private void Record(long id, string action, object? value, string? trace = null, long? financeUserId = null)
    {
        repository.Record(new AuditLog
        {
            EntityType = OfftakeDepositRefundRepository.AuditEntity,
            EntityId = id,
            OccurredAt = Now,
            PerformedByUserId = financeUserId ?? actor.UserId,
            Action = action,
            NewValue = value is null ? null : JsonSerializer.Serialize(value),
            TraceId = trace,
        });
    }

    private static FeatureResult<object> Fail(string code, string message) =>
        FeatureResult<object>.Fail(code, message);
}
