using System.Text.Json;
using AgriSustain.Application.Common;
using AgriSustain.Application.Interfaces.Repositories;
using AgriSustain.Domain.Entities;
using Microsoft.Extensions.Configuration;

namespace AgriSustain.Application.Services.Refunds;

/// <summary>Body of "Gắn với đơn hàng": the order the sender meant, and an optional note on how it was identified.</summary>
public sealed record AssignUnmatchedTransferRequest(string? OrderCode, string? Note);

/// <summary>
/// GBR-37 case D: a bank credit whose content names no order. Finance Staff identify the sender (for example from
/// the bank statement or a customer call), link the credit to the retail order, and the system then refunds the whole
/// amount like any other failed transfer: one Pending refund in UC-FIN-03, the RetailCustomer told with the deadline.
/// </summary>
public sealed class UnmatchedTransferService(IUnmatchedTransferRepository repository, TimeProvider clock,
    IConfiguration? configuration = null)
{
    private const int PageSize = 20;
    public const string Forbidden = "Bạn không có quyền xem giao dịch chưa khớp.";

    private int WorkingDays => Math.Max(1, configuration?.GetValue("Refunds:TransferErrorWorkingDays",
        TransferErrorRefunds.DefaultWorkingDays) ?? TransferErrorRefunds.DefaultWorkingDays);

    public async Task<FeatureResult<object>> ListAsync(long actor, int page, CancellationToken cancellationToken)
    {
        if (!await repository.IsFinanceStaffAsync(actor, cancellationToken))
        {
            return FeatureResult<object>.Fail("FORBIDDEN", Forbidden);
        }
        page = Math.Clamp(page, 1, 100000);
        var (total, items) = await repository.ListAsync(page, PageSize, cancellationToken);
        return FeatureResult<object>.Ok(new
        {
            total,
            page,
            pageSize = PageSize,
            items = items.Select(p => new
            {
                id = p.PaymentTransactionId,
                transactionCode = p.TransactionCode,
                amount = p.Amount,
                paidAt = p.PaidAt,
                content = TransferContent(p.WebhookPayload)
            })
        });
    }

    public async Task<FeatureResult<object>> AssignAsync(long actor, long paymentId,
        AssignUnmatchedTransferRequest? request, CancellationToken cancellationToken)
    {
        if (!await repository.IsFinanceStaffAsync(actor, cancellationToken))
        {
            return FeatureResult<object>.Fail("FORBIDDEN", Forbidden);
        }
        string code = (request?.OrderCode ?? "").Trim().TrimStart('#');
        string? note = string.IsNullOrWhiteSpace(request?.Note) ? null : request!.Note!.Trim();
        if (code.Length is 0 or > 50 || note?.Length > 500)
        {
            return FeatureResult<object>.Fail("VALIDATION",
                "Vui lòng nhập mã đơn hàng (tối đa 50 ký tự); ghi chú tối đa 500 ký tự.");
        }

        var payment = await repository.FindUnlinkedAsync(paymentId, cancellationToken);
        if (payment is null)
        {
            return FeatureResult<object>.Fail("CONFLICT",
                "Giao dịch không còn ở trạng thái chưa khớp. Vui lòng tải lại danh sách.");
        }
        var order = await repository.FindOrderAsync(code, cancellationToken);
        if (order is null || !TransferErrorRefunds.AppliesTo(order))
        {
            return FeatureResult<object>.Fail("VALIDATION", $"Không tìm thấy đơn bán lẻ có mã {code}.");
        }

        DateTime now = clock.GetUtcNow().UtcDateTime;
        DateTime receivedAt = payment.PaidAt ?? now;
        var kind = TransferErrorRefunds.Classify(order, receivedAt, payment.Amount);
        payment.OrderId = order.OrderId;
        payment.Order = order;
        DateTime dueAt = TransferErrorRefunds.DueAt(now, WorkingDays);
        var account = await repository.DefaultAccountAsync(order.BuyerUserId, cancellationToken);
        var refund = TransferErrorRefunds.Create(payment, order, account, kind, payment.TransactionCode, dueAt, now);
        payment.RefundTransactions.Add(refund);
        string content = TransferErrorRefunds.CustomerMessage(kind, order, refund, dueAt, account is null);
        foreach (string channel in new[] { "InApp", "Email" })
        {
            repository.AddNotification(new Notification
            {
                UserId = order.BuyerUserId,
                Title = "Khoản chuyển khoản sẽ được hoàn lại",
                Content = content,
                NotificationType = TransferErrorRefunds.NotificationType,
                DeliveryChannel = channel,
                DeliveryStatus = channel == "Email" ? "Pending" : "Sent",
                RelatedRecordType = "Order",
                RelatedRecordId = order.OrderId,
                PayloadJson = $"transfer-refund:{payment.TransactionCode}:customer:{channel}",
                SentAt = now
            });
        }
        repository.AddAudit(new AuditLog
        {
            PerformedByUserId = actor,
            EntityType = "PaymentTransaction",
            EntityId = payment.PaymentTransactionId,
            Action = "UnmatchedTransferLinked",
            OldValue = "Unlinked",
            NewValue = JsonSerializer.Serialize(new { order.OrderCode, refund.RefundCode, refund.Amount }),
            Reason = note,
            OccurredAt = now
        });
        await repository.SaveChangesAsync(cancellationToken);
        return FeatureResult<object>.Ok(new
        {
            refundCode = refund.RefundCode,
            message = $"Đã gắn giao dịch {payment.TransactionCode} với đơn {order.OrderCode} và tạo yêu cầu hoàn "
                + $"{refund.RefundCode} ({refund.Amount:N0} đ), hạn hoàn {TransferErrorRefunds.LocalDate(dueAt)}. "
                + "Đã thông báo cho khách hàng."
        });
    }

    /// <summary>The transfer content from the stored gateway payload (webhook or SePay API row), if any.</summary>
    public static string? TransferContent(string? payload)
    {
        if (string.IsNullOrWhiteSpace(payload))
        {
            return null;
        }
        try
        {
            using var document = JsonDocument.Parse(payload);
            foreach (string name in new[] { "content", "Content", "transaction_content", "description", "Description" })
            {
                if (document.RootElement.ValueKind == JsonValueKind.Object
                    && document.RootElement.TryGetProperty(name, out var value)
                    && value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(value.GetString()))
                {
                    return value.GetString();
                }
            }
        }
        catch (JsonException)
        {
            // Older rows may hold a non-JSON payload.
        }
        return null;
    }
}
