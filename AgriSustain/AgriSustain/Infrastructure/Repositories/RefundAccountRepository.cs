using System.Text.Json;
using AgriSustain.Application.Common;
using AgriSustain.Application.Services.Profiles;
using AgriSustain.Application.Services.Refunds;
using AgriSustain.Domain.Entities;
using AgriSustain.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace AgriSustain.Infrastructure.Repositories;

/// <summary>
/// UC-FIN-08 over dbo.RefundTransaction. The request belongs to the user who submitted the
/// complaint, or to the buyer of the paid order. Transfer failures are read from the
/// "RefundTransferFailed" audit rows written by UC-FIN-03.
/// </summary>
public sealed class RefundAccountRepository(AgriSustainContext db) : IRefundAccountRepository
{
    private const string EntityType = "RefundTransaction";

    public async Task<IReadOnlyList<RefundRequestRecord>> ListMineAsync(long userId, CancellationToken cancellationToken)
    {
        var ids = await Mine(userId).OrderByDescending(r => r.RefundTransactionId)
            .Select(r => r.RefundTransactionId).ToListAsync(cancellationToken);
        var list = new List<RefundRequestRecord>();
        foreach (long id in ids)
        {
            if (await FindMineAsync(userId, id, cancellationToken) is { } record) list.Add(record);
        }

        return list;
    }

    public async Task<RefundRequestRecord?> FindMineAsync(long userId, long refundId, CancellationToken cancellationToken)
    {
        var row = await Mine(userId).AsNoTracking()
            .Where(r => r.RefundTransactionId == refundId)
            .Select(r => new
            {
                r.RefundTransactionId,
                r.RefundCode,
                OrderCode = r.ContractTerminationRequest != null ? r.ContractTerminationRequest.B2bcontract.ContractNumber : r.PaymentTransaction.Order != null ? r.PaymentTransaction.Order.OrderCode : null,
                FarmName = r.ContractTerminationRequest != null ? r.ContractTerminationRequest.B2bcontract.FarmerProfile.FarmName : r.DisputeTicket != null && r.DisputeTicket.SellerOrder != null
                    ? r.DisputeTicket.SellerOrder.FarmerProfile.FarmName : null,
                r.Amount,
                r.Reason,
                r.RefundStatus,
                ApprovedAt = r.ContractTerminationRequest != null ? r.ContractTerminationRequest.ResolvedAt : r.DisputeTicket != null ? r.DisputeTicket.DecisionAt : null,
                r.ReceiverBankCode,
                ReceiverBankShortName = r.ReceiverBankCodeNavigation != null ? r.ReceiverBankCodeNavigation.ShortName : null,
                r.ReceiverAccountNumber,
                r.ReceiverAccountHolder,
                r.ReceiverAccountProvidedAt,
                r.RequestKey
            })
            .FirstOrDefaultAsync(cancellationToken);
        if (row is null) return null;

        string? farmName = row.FarmName;
        DateTime? approvedAt = row.ApprovedAt;
        if (FarmerRejectedSellerOrderId(row.RequestKey) is { } sellerOrderId)
        {
            // UC-FAR-06 refunds have no complaint: the seller order comes from the RequestKey (F1 option a).
            var rejected = await db.SellerOrders.AsNoTracking()
                .Where(o => o.SellerOrderId == sellerOrderId)
                .Select(o => new
                {
                    o.FarmerProfile.FarmName,
                    RejectedAt = o.OrderStatusHistories.OrderByDescending(h => h.OccurredAt)
                        .Select(h => (DateTime?)h.OccurredAt).FirstOrDefault()
                })
                .FirstOrDefaultAsync(cancellationToken);
            farmName ??= rejected?.FarmName;
            approvedAt ??= rejected?.RejectedAt;
        }

        var failure = await db.AuditLogs.AsNoTracking()
            .Where(a => a.EntityType == EntityType && a.EntityId == refundId && a.Action == AuditActions.RefundTransferFailed)
            .OrderByDescending(a => a.OccurredAt)
            .Select(a => new { a.Reason, a.OccurredAt })
            .FirstOrDefaultAsync(cancellationToken);

        return new RefundRequestRecord(row.RefundTransactionId, userId, row.RefundCode, row.OrderCode, farmName,
            row.Amount, row.Reason, row.RefundStatus, approvedAt, row.ReceiverBankCode, row.ReceiverBankShortName,
            row.ReceiverAccountNumber, row.ReceiverAccountHolder, row.ReceiverAccountProvidedAt,
            failure?.Reason, failure?.OccurredAt, row.RequestKey.StartsWith("farmer-reject:")
                && await db.RefundTransactions.AnyAsync(x => x.RefundTransactionId == refundId
                    && x.PaymentTransaction.Order != null && x.PaymentTransaction.Order.OrderType == "Retail", cancellationToken));
    }

    public async Task<IReadOnlyList<RefundHistoryDto>> HistoryAsync(long refundId, CancellationToken cancellationToken)
    {
        var rows = await db.AuditLogs.AsNoTracking()
            .Where(a => a.EntityType == EntityType && a.EntityId == refundId)
            .OrderBy(a => a.OccurredAt)
            .Select(a => new
            {
                a.Action, a.Reason, a.NewValue, a.OccurredAt,
                Role = a.PerformedByUser != null ? a.PerformedByUser.Role : null
            })
            .ToListAsync(cancellationToken);

        return rows.Select(a => new RefundHistoryDto(Label(a.Action), ActorLabel(a.Role),
            a.Action is AuditActions.RefundAccountProvided or AuditActions.RefundAccountChanged ? MaskedFrom(a.NewValue) : a.Reason,
            a.OccurredAt)).ToList();
    }

    public async Task<bool> SaveReceiverAsync(long refundId, string bankCode, string accountNumber,
        string accountHolder, long userId, DateTime now, CancellationToken cancellationToken)
    {
        var refund = await Mine(userId).FirstOrDefaultAsync(r => r.RefundTransactionId == refundId
            && (!r.RequestKey.StartsWith("farmer-reject:") || r.PaymentTransaction.Order == null || r.PaymentTransaction.Order.OrderType != "Retail")
            && (r.RefundStatus == RefundTransaction.StatusPending || r.RefundStatus == "Failed"),
            cancellationToken);
        if (refund is null) return false;

        bool changed = refund.ReceiverAccountNumber is not null;
        string? before = refund.ReceiverAccountNumber is null ? null
            : $"{refund.ReceiverBankCode} {BankAccountService.Mask(refund.ReceiverAccountNumber)}";
        refund.ReceiverBankCode = bankCode;
        refund.ReceiverAccountNumber = accountNumber;
        refund.ReceiverAccountHolder = accountHolder;
        refund.ReceiverAccountProvidedAt = now;

        db.AuditLogs.Add(new AuditLog
        {
            PerformedByUserId = userId,
            EntityType = EntityType,
            EntityId = refundId,
            Action = changed ? AuditActions.RefundAccountChanged : AuditActions.RefundAccountProvided,
            OldValue = before is null ? null : JsonSerializer.Serialize(new { Account = before }),
            NewValue = JsonSerializer.Serialize(new
            {
                Account = $"{bankCode} {BankAccountService.Mask(accountNumber)}", AccountHolder = accountHolder
            }),
            OccurredAt = now
        });

        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateException)
        {
            return false;
        }
    }

    /// <summary>Seller order of a Farmer-rejection refund: RequestKey farmer-reject:{sellerOrderId}:{paymentId}:{allocationId}.</summary>
    internal static long? FarmerRejectedSellerOrderId(string? requestKey)
    {
        const string prefix = "farmer-reject:";
        if (requestKey is null || !requestKey.StartsWith(prefix, StringComparison.Ordinal)) return null;
        var rest = requestKey.AsSpan(prefix.Length);
        int end = rest.IndexOf(':');
        return long.TryParse(end < 0 ? rest : rest[..end], out long id) ? id : null;
    }

    private IQueryable<RefundTransaction> Mine(long userId) =>
        db.RefundTransactions.Where(r =>
            (r.ContractTerminationRequest != null && r.ContractTerminationRequest.B2bcontract.WholesaleBuyerProfile.UserId == userId)
            || (r.DisputeTicket != null && r.DisputeTicket.SubmittedByUserId == userId)
            || (r.DisputeTicket == null && r.PaymentTransaction.Order != null
                && r.PaymentTransaction.Order.BuyerUserId == userId)
            || (r.ContractTerminationRequest != null
                && r.ContractTerminationRequest.RequestStatus == "Approved"
                && r.ContractTerminationRequest.B2bcontract.WholesaleBuyerProfile.UserId == userId));

    private static string Label(string action) => action switch
    {
        AuditActions.RefundAccountProvided => "Cung cấp tài khoản nhận tiền",
        AuditActions.RefundAccountChanged => "Đổi tài khoản nhận tiền",
        AuditActions.RefundTransferFailed => "Chuyển khoản thất bại",
        AuditActions.RemindRefundAccount => "Nhắc cung cấp tài khoản nhận tiền",
        "CompleteRefund" => "Đã chuyển khoản hoàn tiền",
        _ => action
    };

    private static string ActorLabel(string? role) => role switch
    {
        "RetailCustomer" or "WholesaleBuyer" => "Khách hàng",
        "FinanceStaff" or "Finance Staff" => "Nhân viên tài chính",
        "CustomerSupport" or "Customer Support" => "Bộ phận hỗ trợ",
        null => "Hệ thống",
        _ => role
    };

    private static string? MaskedFrom(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.TryGetProperty("Account", out var account) ? account.GetString() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
