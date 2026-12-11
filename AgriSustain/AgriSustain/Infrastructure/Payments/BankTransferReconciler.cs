using System.Data;
using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using AgriSustain.Application.Services;
using AgriSustain.Application.Services.B2B;
using AgriSustain.Application.Services.Finance;
using AgriSustain.Application.Services.PreOrders;
using AgriSustain.Application.Services.Refunds;
using AgriSustain.Domain.Entities;
using AgriSustain.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace AgriSustain.Infrastructure.Payments;

/// <summary>An incoming bank credit reported by a gateway webhook (SePay).</summary>
/// <param name="ReferenceTexts">Fields that may carry the order reference, in priority order.</param>
public sealed record BankTransfer(
    string Gateway,
    string TransactionCode,
    decimal Amount,
    DateTime? PaidAt,
    string? ProviderReference,
    string RawPayload,
    IReadOnlyList<string?> ReferenceTexts);

public enum BankTransferOutcome { Duplicate, Success, AmountMismatch, Unmatched }

public sealed record BankTransferResult(BankTransferOutcome Outcome, string TransactionCode, Order? Order, decimal Amount);

/// <summary>
/// Records each bank credit once (keyed by TransactionCode) and confirms the matching retail order
/// when it is still awaiting payment and the full amount arrived.
/// </summary>
public sealed class BankTransferReconciler(
    AgriSustainContext db,
    ILogger<BankTransferReconciler> logger,
    IConfiguration? configuration = null)
{
    private static readonly HttpClient SePayHttpClient = new() { Timeout = TimeSpan.FromSeconds(8) };
    private static DateTime _lastSePayPollUtc = DateTime.MinValue;

    // Transfer content is "RC" + the first 16 hex digits of the order code (see QrPaymentScreen);
    // banks may drop the dash or wrap the text with their own prefixes/suffixes.
    private static readonly Regex RetailReference =
        new(@"RC-?([0-9A-F]{16})", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex LegacyReference =
        new(@"ORD-?([A-Z0-9]+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>
    /// Fallback polling against SePay user API when local ngrok/webhook tunnel is offline.
    /// </summary>
    public async Task TrySyncIncomingFromSePayApiAsync(CancellationToken cancellationToken)
    {
        var token = configuration?["Payment:SePay:ApiToken"] ?? configuration?["Payouts:SePayApiToken"];
        var account = configuration?["Payment:SePay:AccountNumber"]?.Trim();
        var bank = configuration?["Payment:SePay:BankShortName"]?.Trim();
        if (string.IsNullOrWhiteSpace(token) || string.IsNullOrEmpty(account) || string.IsNullOrEmpty(bank))
        {
            return;
        }

        var now = DateTime.UtcNow;
        if ((now - _lastSePayPollUtc).TotalSeconds < 2.5)
        {
            return;
        }
        _lastSePayPollUtc = now;

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get,
                "https://my.sepay.vn/userapi/transactions/list?limit=15&account_number=" + Uri.EscapeDataString(account));
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Trim());
            using var res = await SePayHttpClient.SendAsync(req, cancellationToken);
            if (!res.IsSuccessStatusCode)
            {
                return;
            }

            using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(cancellationToken));
            if (!doc.RootElement.TryGetProperty("transactions", out var txArray) || txArray.ValueKind != JsonValueKind.Array)
            {
                return;
            }

            foreach (var item in txArray.EnumerateArray())
            {
                string GetStr(string prop) => item.TryGetProperty(prop, out var v) && v.ValueKind != JsonValueKind.Null ? v.ToString() : "";

                if (GetStr("account_number").Trim() != account
                    || !FarmerPayoutRules.SameBank(GetStr("bank_brand_name"), bank)
                    || !decimal.TryParse(GetStr("amount_in"), NumberStyles.Number, CultureInfo.InvariantCulture, out var amountIn)
                    || !decimal.TryParse(GetStr("amount_out"), NumberStyles.Number, CultureInfo.InvariantCulture, out var amountOut)
                    || amountIn <= 0 || amountOut != 0)
                {
                    continue;
                }

                var idStr = GetStr("id");
                if (string.IsNullOrWhiteSpace(idStr))
                {
                    continue;
                }

                DateTime? paidAt = DateTime.TryParseExact(
                    GetStr("transaction_date"),
                    "yyyy-MM-dd HH:mm:ss",
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.None,
                    out var vnTime)
                    ? new DateTimeOffset(vnTime, TimeSpan.FromHours(7)).UtcDateTime
                    : null;
                if (paidAt is null || paidAt > now) continue;

                var content = GetStr("transaction_content");
                var code = GetStr("code");
                if (ContractPaymentRules.FindLineId([code, content]) is not null
                    || SubscriptionRules.FindReference([code, content]) is not null) continue;
                var refNum = GetStr("reference_number");

                await RecordAsync(
                    new BankTransfer(
                        "SePay",
                        $"SEPAY-{idStr}",
                        amountIn,
                        paidAt,
                        refNum,
                        item.GetRawText(),
                        [code, content]),
                    cancellationToken);
            }
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "SePay userapi fallback poll skipped.");
        }
    }

    public async Task<BankTransferResult> RecordAsync(BankTransfer transfer, CancellationToken cancellationToken)
    {
        if (db.Database.CurrentTransaction != null)
            return await RecordInTransactionAsync(transfer, null, null, cancellationToken);

        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
            var result = await RecordInTransactionAsync(transfer, null, null, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return result;
        }
        catch (DbUpdateException)
        {
            db.ChangeTracker.Clear();
            var code = transfer.TransactionCode[..Math.Min(100, transfer.TransactionCode.Length)];
            if (await IsRecordedAsync(code, transfer.Gateway, transfer.ProviderReference?.Trim(), cancellationToken))
                return new(BankTransferOutcome.Duplicate, code, null, transfer.Amount);
            throw;
        }
    }

    private Task<bool> IsRecordedAsync(string code, string gateway, string? providerReference, CancellationToken ct) =>
        db.PaymentTransactions.AsNoTracking().AnyAsync(p => p.TransactionCode == code
            || providerReference != null && providerReference != "" && p.GatewayProvider == gateway
                && p.ProviderTransactionReference == providerReference, ct);

    internal async Task<BankTransferResult> RecordInTransactionAsync(
        BankTransfer transfer, long? orderId, long? paymentId, CancellationToken cancellationToken)
    {
        var code = transfer.TransactionCode.Length > 100 ? transfer.TransactionCode[..100] : transfer.TransactionCode;
        var providerReference = string.IsNullOrWhiteSpace(transfer.ProviderReference)
            ? null : transfer.ProviderReference.Trim();
        if (await IsRecordedAsync(code, transfer.Gateway, providerReference, cancellationToken))
        {
            logger.LogInformation("{Gateway} transfer {Code} was already processed.", transfer.Gateway, code);
            return new(BankTransferOutcome.Duplicate, code, null, transfer.Amount);
        }

        orderId ??= (await FindOrderAsync(transfer, cancellationToken))?.OrderId;
        var order = orderId is long id ? await db.Orders
            .FromSqlInterpolated($"SELECT * FROM dbo.[Order] WITH (UPDLOCK,HOLDLOCK) WHERE OrderId = {id}")
            .Include(o => o.SellerOrders).Include(o => o.PaymentTransactions)
            .AsSplitQuery().SingleOrDefaultAsync(cancellationToken) : null;
        var now = DateTime.UtcNow;
        var paidAt = transfer.PaidAt ?? now;
        var payment = order?.PaymentTransactions.FirstOrDefault(p => p.GatewayProvider == transfer.Gateway
            && (p.PaymentStatus is "Pending" or "AwaitingPayment" or "Processing")
            && (paymentId.HasValue ? p.PaymentTransactionId == paymentId : p.RequestKey == "ORDER-" + order.OrderCode));
        var outcome = order is null || order.OrderStatus is not ("PendingPayment" or "Pending")
            || order.PaymentTransactions.Any(p => FinancePaymentRules.Captured.Contains(p.PaymentStatus))
            // The bank stamps transfers to the minute, so a transfer made right after checkout can look older than the
            // order. The unique order code in the content and the exact amount identify the order; time only caps expiry.
            || order.ReservationExpiresAt < paidAt
            || paymentId.HasValue && payment == null
            || payment != null && !FinancePaymentRules.MatchesReference(transfer.ReferenceTexts,
                FinancePaymentRules.OrderReference(order.OrderCode))
            ? BankTransferOutcome.Unmatched
            : transfer.Amount <= 0 || transfer.Amount != order.FinalAmount || payment != null && transfer.Amount != payment.Amount
                ? BankTransferOutcome.AmountMismatch : BankTransferOutcome.Success;

        if (outcome != BankTransferOutcome.Success || payment == null)
        {
            payment = new PaymentTransaction
            {
                OrderId = order?.OrderId,
                GatewayProvider = transfer.Gateway,
                Amount = transfer.Amount,
                PaymentType = "Transfer",
                PaymentPurpose = "RetailOrderPayment",
                RequestedAt = now,
                RequestKey = Guid.NewGuid().ToString("N")
            };
            db.PaymentTransactions.Add(payment);
        }
        payment.TransactionCode = code;
        payment.PaymentStatus = outcome.ToString();
        payment.WebhookPayload = transfer.RawPayload;
        payment.PaidAt = paidAt;
        payment.ProviderTransactionReference = providerReference;
        if (outcome is BankTransferOutcome.AmountMismatch or BankTransferOutcome.Unmatched)
        {
            await QueueTransferRefundAsync(transfer, order, payment, code, now, cancellationToken);
        }

        IReadOnlyList<long> appliedVouchers = [];
        if (outcome == BankTransferOutcome.Success)
        {
            if (order!.IsPreOrder)
            {
                await ConfirmPreOrderAsync(order, transfer, now, cancellationToken);
            }
            else
            {
                ConfirmOrder(order, transfer, now);
                await KeepPaidReservationsAsync(order, cancellationToken);
            }
            appliedVouchers = await ApplyVoucherUsesAsync(order!, now, cancellationToken);
        }

        await db.SaveChangesAsync(cancellationToken);
        foreach (var voucher in appliedVouchers.GroupBy(id => id))
        {
            int uses = voucher.Count();
            // Atomic increment, so two orders paid at the same time cannot lose a use.
            await db.Vouchers.Where(v => v.VoucherId == voucher.Key)
                .ExecuteUpdateAsync(set => set.SetProperty(v => v.UsedCount, v => v.UsedCount + uses),
                    cancellationToken);
        }

        logger.LogInformation("{Gateway} transfer {Code}: order={OrderCode}, amount={Amount}, outcome={Outcome}",
            transfer.Gateway, code, order?.OrderCode, transfer.Amount, outcome);
        return new(outcome, code, order, transfer.Amount);
    }

    /// <summary>Working days within which a refund of a failed transfer is promised (GBR-37).</summary>
    private int RefundWorkingDays =>
        Math.Max(1, configuration?.GetValue("Refunds:TransferErrorWorkingDays", TransferErrorRefunds.DefaultWorkingDays)
            ?? TransferErrorRefunds.DefaultWorkingDays);

    /// <summary>
    /// GBR-37 / UC-RC-03 AF3, AF8: a credit that cannot pay its retail order (wrong amount, late, or the order was
    /// already paid) gets one Pending refund request for the whole amount, and the RetailCustomer and Finance Staff
    /// are told in-system and by email with the refund deadline. A credit that names no order is reported to Finance
    /// Staff, who link it to an order later. Saved with the payment in the same transaction.
    /// </summary>
    private async Task QueueTransferRefundAsync(BankTransfer transfer, Order? order, PaymentTransaction payment,
        string code, DateTime now, CancellationToken cancellationToken)
    {
        if (transfer.Amount <= 0)
        {
            return;
        }

        var financeUsers = await db.Users.AsNoTracking()
            .Where(u => u.Status == "Active" && (u.Role == "FinanceStaff" || u.Role == "Finance Staff"))
            .Select(u => u.UserId).ToListAsync(cancellationToken);
        if (order is null)
        {
            string content = TransferErrorRefunds.UnidentifiedMessage(code, transfer.Amount,
                transfer.ReferenceTexts.FirstOrDefault(text => !string.IsNullOrWhiteSpace(text)));
            foreach (long userId in financeUsers)
            {
                QueueNotice(userId, "Giao dịch chuyển khoản chưa khớp đơn hàng", content, "PaymentTransaction", null,
                    $"transfer-unmatched:{code}:{userId}", now);
            }
            return;
        }

        if (!TransferErrorRefunds.AppliesTo(order))
        {
            return;
        }

        var kind = TransferErrorRefunds.Classify(order, payment.PaidAt ?? now, transfer.Amount);
        var account = await db.UserBankAccounts.AsNoTracking().SingleOrDefaultAsync(a =>
            a.UserId == order.BuyerUserId && a.IsDefault && a.BankCodeNavigation.IsActive, cancellationToken);
        DateTime dueAt = TransferErrorRefunds.DueAt(payment.PaidAt ?? now, RefundWorkingDays);
        var refund = TransferErrorRefunds.Create(payment, order, account, kind, code, dueAt, now);
        payment.RefundTransactions.Add(refund);
        QueueNotice(order.BuyerUserId, "Khoản chuyển khoản sẽ được hoàn lại",
            TransferErrorRefunds.CustomerMessage(kind, order, refund, dueAt, account is null),
            "Order", order.OrderId, $"transfer-refund:{code}:customer", now);
        foreach (long userId in financeUsers)
        {
            QueueNotice(userId, "Yêu cầu hoàn tiền chuyển khoản lỗi",
                TransferErrorRefunds.FinanceMessage(kind, order, refund, dueAt), "Order", order.OrderId,
                $"transfer-refund:{code}:{userId}", now);
        }
    }

    /// <summary>One in-system notice and one queued email (sent and retried by the order email worker).</summary>
    private void QueueNotice(long userId, string title, string content, string recordType, long? recordId,
        string payloadKey, DateTime now)
    {
        foreach (string channel in new[] { "InApp", "Email" })
        {
            db.Notifications.Add(new Notification
            {
                UserId = userId,
                Title = title,
                Content = content,
                NotificationType = TransferErrorRefunds.NotificationType,
                DeliveryChannel = channel,
                DeliveryStatus = channel == "Email" ? "Pending" : "Sent",
                RelatedRecordType = recordType,
                RelatedRecordId = recordId,
                PayloadJson = $"{payloadKey}:{channel}",
                SentAt = now
            });
        }
    }

    /// <summary>
    /// UC-PS-01 / BR-PV-06: once the order is paid, its held platform-voucher use becomes Applied and
    /// counts in the voucher's used count (used / total, Exhausted). Returns the voucher of each use.
    /// </summary>
    private async Task<IReadOnlyList<long>> ApplyVoucherUsesAsync(Order order, DateTime now,
        CancellationToken cancellationToken)
    {
        var held = await db.VoucherRedemptions
            .Where(r => r.OrderId == order.OrderId && r.Status == VoucherRedemptionStatus.Reserved)
            .ToListAsync(cancellationToken);
        foreach (var redemption in held)
        {
            redemption.Status = VoucherRedemptionStatus.Applied;
            redemption.AppliedAt = now;
        }

        return held.Select(r => r.VoucherId).ToList();
    }

    /// <summary>
    /// The batch quantity held at checkout expired with the 15-minute payment window. Once paid it belongs to the
    /// order, so the hold no longer expires; otherwise the farm could not confirm the order after that window.
    /// </summary>
    private async Task KeepPaidReservationsAsync(Order order, CancellationToken cancellationToken)
    {
        var allocations = await db.OrderItemBatchAllocations
            .Where(x => x.OrderItem.SellerOrder.OrderId == order.OrderId && x.AllocationStatus == "Reserved"
                && x.ExpiresAt != null)
            .ToListAsync(cancellationToken);
        foreach (var allocation in allocations)
        {
            allocation.ExpiresAt = null;
        }
    }

    private void ConfirmOrder(Order order, BankTransfer transfer, DateTime now)
    {
        order.OrderStatus = "Pending";
        foreach (var sellerOrder in order.SellerOrders)
        {
            sellerOrder.OrderStatusHistories.Add(new OrderStatusHistory
            {
                OldStatus = sellerOrder.Status,
                NewStatus = "Pending",
                OccurredAt = now,
                Reason = $"Thanh toán thành công qua {transfer.Gateway}, chờ người bán xác nhận"
            });
            sellerOrder.Status = "Pending";
        }

        db.Notifications.Add(new Notification
        {
            UserId = order.BuyerUserId,
            Title = "Thanh toán chuyển khoản thành công",
            Content = $"Đơn hàng #{order.OrderCode} đã thanh toán thành công {transfer.Amount:N0} đ qua {transfer.Gateway}. Đơn hàng đang chờ người bán xác nhận.",
            NotificationType = "OrderPayment",
            DeliveryChannel = "InApp",
            DeliveryStatus = "Sent",
            SentAt = now,
            RelatedRecordType = "Order",
            RelatedRecordId = order.OrderId
        });
    }

    /// <summary>
    /// UC-RC-09 Step 10: a paid pre-order waits for the harvest (Awaiting Harvest) instead of going to the Farmer; its
    /// reservation becomes Confirmed and the quantity is counted as committed in the campaign. MSG208 is sent
    /// in-system and by email.
    /// </summary>
    private async Task ConfirmPreOrderAsync(Order order, BankTransfer transfer, DateTime now,
        CancellationToken cancellationToken)
    {
        var reservations = await db.PreOrderReservations.Include(r => r.PreOrderCampaign)
            .Where(r => r.OrderItem.SellerOrder.OrderId == order.OrderId
                && (r.ReservationStatus == PreOrderRules.Reserved || r.ReservationStatus == "Pending"))
            .ToListAsync(cancellationToken);
        foreach (var reservation in reservations)
        {
            reservation.ReservationStatus = PreOrderRules.Confirmed;
            reservation.PreOrderCampaign.CommittedYield += reservation.Quantity;
        }
        order.OrderStatus = PreOrderRules.AwaitingHarvest;
        foreach (var sellerOrder in order.SellerOrders)
        {
            sellerOrder.OrderStatusHistories.Add(new OrderStatusHistory
            {
                OldStatus = sellerOrder.Status,
                NewStatus = PreOrderRules.AwaitingHarvest,
                OccurredAt = now,
                Reason = $"Thanh toán đặt trước thành công qua {transfer.Gateway}, chờ thu hoạch"
            });
            sellerOrder.Status = PreOrderRules.AwaitingHarvest;
        }
        var campaign = reservations.Select(r => r.PreOrderCampaign).FirstOrDefault();
        var window = campaign?.DeliveryFrom is DateOnly from && campaign.DeliveryTo is DateOnly to
            ? $"{from:dd/MM/yyyy} - {to:dd/MM/yyyy}" : "theo chiến dịch";
        var content = $"MSG208: Đơn đặt trước {order.OrderCode} đã được xác nhận ({PreOrderRules.Vnd(transfer.Amount)} qua {transfer.Gateway}). "
            + $"Dự kiến giao {window}.";
        foreach (var notice in PreOrderCancellation.Notices(order.BuyerUserId, "Đặt trước thành công", content,
                     "Order", order.OrderId, now, $"preorder-paid:{order.OrderId}"))
        {
            db.Notifications.Add(notice);
        }
    }

    private async Task<Order?> FindOrderAsync(BankTransfer transfer, CancellationToken cancellationToken)
    {
        var rawTexts = transfer.ReferenceTexts
            .Where(t => !string.IsNullOrWhiteSpace(t))
            .Select(t => t!.Trim())
            .ToList();

        if (rawTexts.Count == 0)
        {
            return null;
        }

        // 1. Standard regex matching for Retail ("RC" + 16 hex chars)
        foreach (var text in rawTexts)
        {
            var retail = RetailReference.Match(text);
            if (retail.Success)
            {
                var prefix = "RC-" + retail.Groups[1].Value.ToLowerInvariant();
                var order = await db.Orders.AsNoTracking()
                    .Where(o => o.OrderCode.StartsWith(prefix))
                    .OrderByDescending(o => o.OrderId)
                    .FirstOrDefaultAsync(cancellationToken);
                if (order is not null)
                {
                    return order;
                }
            }

            var legacy = LegacyReference.Match(text);
            if (legacy.Success)
            {
                var legacyCode = "ORD-" + legacy.Groups[1].Value.ToUpperInvariant();
                var order = await db.Orders.AsNoTracking()
                    .FirstOrDefaultAsync(o => o.OrderCode == legacyCode, cancellationToken);
                if (order is not null)
                {
                    return order;
                }
            }
        }

        // 2. Exact match against database OrderCode
        foreach (var text in rawTexts)
        {
            var order = await db.Orders.AsNoTracking()
                .FirstOrDefaultAsync(o => o.OrderCode == text, cancellationToken);
            if (order is not null)
            {
                return order;
            }
        }

        // 3. Multi-strategy normalized matching across all pending orders
        var normalizedTexts = rawTexts
            .Select(t => Regex.Replace(t, @"[^A-Za-z0-9]", "").ToUpperInvariant())
            .Where(t => t.Length > 0).ToList();

        var pendingOrders = await db.Orders.AsNoTracking()
            .Where(o => o.OrderStatus == "PendingPayment" || o.OrderStatus == "Pending")
            .OrderByDescending(o => o.OrderId)
            .Take(100)
            .ToListAsync(cancellationToken);

        foreach (var order in pendingOrders)
        {
            var normOrderCode = Regex.Replace(order.OrderCode, @"[^A-Za-z0-9]", "").ToUpperInvariant();
            var napasTruncated = normOrderCode.Length > 18 ? normOrderCode[..18] : normOrderCode;
            var rc16Prefix = normOrderCode.StartsWith("RC") && normOrderCode.Length >= 18 ? normOrderCode[..18] : null;

            foreach (var normText in normalizedTexts)
            {
                if (normText.Contains(normOrderCode) || normOrderCode.Contains(normText))
                {
                    return order;
                }

                if (normText.Contains(napasTruncated))
                {
                    return order;
                }

                if (rc16Prefix != null && normText.Contains(rc16Prefix))
                {
                    return order;
                }
            }
        }

        logger.LogWarning("No order matches {Gateway} transfer {Code}: {Texts}",
            transfer.Gateway, transfer.TransactionCode, string.Join(" | ", transfer.ReferenceTexts));
        return null;
    }
}
