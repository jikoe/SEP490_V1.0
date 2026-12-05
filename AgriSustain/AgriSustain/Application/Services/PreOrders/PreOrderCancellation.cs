using AgriSustain.Domain.Entities;

namespace AgriSustain.Application.Services.PreOrders;

/// <summary>
/// Cancels one pre-order (BR-PRE-05) and creates its refund requests for Finance Staff (UC-FIN-03). Used when the
/// customer cancels (UC-RC-09) and when the Farmer cancels the campaign (UC-FAR-05).
/// </summary>
public static class PreOrderCancellation
{
    public const string EmailType = "PreOrderEmail";
    public const string InAppType = "PreOrder";

    /// <summary>
    /// Cancels items, seller orders (with a status-history row) and the order; a paid reservation gives its quantity
    /// back to the campaign, an unpaid one is released and its SePay request expires. When <paramref name="refund"/>
    /// is above 0, pending refund requests are added to the captured payments, oldest first.
    /// </summary>
    /// <returns>The refund requests created.</returns>
    /// <exception cref="InvalidOperationException">The captured payments cannot cover the refund.</exception>
    public static IReadOnlyList<RefundTransaction> Cancel(Order order, decimal refund, string reason, string keyPrefix,
        long actorUserId, UserBankAccount? account, DateTime nowUtc)
    {
        foreach (var seller in order.SellerOrders)
        {
            foreach (var item in seller.OrderItems)
            {
                if (item.PreOrderReservation is { } reservation)
                {
                    if (reservation.ReservationStatus == PreOrderRules.Confirmed)
                    {
                        var campaign = reservation.PreOrderCampaign;
                        campaign.CommittedYield = Math.Max(0, campaign.CommittedYield - reservation.Quantity);
                        reservation.ReservationStatus = PreOrderRules.ReservationCancelled;
                    }
                    else if (reservation.ReservationStatus is PreOrderRules.Reserved or "Pending")
                    {
                        reservation.ReservationStatus = PreOrderRules.Released;
                    }
                }
                item.ItemStatus = "Cancelled";
            }
            seller.OrderStatusHistories.Add(new OrderStatusHistory
            {
                OldStatus = seller.Status, NewStatus = "Cancelled", OccurredAt = nowUtc,
                ChangedByUserId = actorUserId, Reason = Trim(reason)
            });
            seller.Status = "Cancelled";
        }
        order.OrderStatus = "Cancelled";
        FinancePaymentRules.ExpireSePayRequest(order);
        return AddRefunds(order, refund, reason, keyPrefix, actorUserId, account, nowUtc);
    }

    /// <summary>
    /// Adds pending refund requests for <paramref name="refund"/> to the captured payments of the order, oldest
    /// first, without going above what each payment can still refund. Nothing is added when the amount is 0.
    /// </summary>
    /// <exception cref="InvalidOperationException">The captured payments cannot cover the refund.</exception>
    public static IReadOnlyList<RefundTransaction> AddRefunds(Order order, decimal refund, string reason,
        string keyPrefix, long actorUserId, UserBankAccount? account, DateTime nowUtc)
    {
        var created = new List<RefundTransaction>();
        var remaining = refund;
        foreach (var payment in order.PaymentTransactions.Where(FinancePaymentRules.IsCaptured)
                     .OrderBy(x => x.PaymentTransactionId))
        {
            if (remaining <= 0)
            {
                break;
            }
            var available = payment.Amount - payment.RefundTransactions.Where(x => x.ReservesPayment).Sum(x => x.Amount);
            var amount = Math.Min(remaining, available);
            if (amount <= 0)
            {
                continue;
            }
            var refundTransaction = new RefundTransaction
            {
                PaymentTransactionId = payment.PaymentTransactionId,
                // Replaced by the Finance Staff member who records the transfer.
                ProcessedByUserId = actorUserId,
                RefundCode = "PRF" + Guid.NewGuid().ToString("N")[..20].ToUpperInvariant(),
                Amount = amount, Reason = Trim(reason), RefundStatus = RefundTransaction.StatusPending,
                RequestKey = $"{keyPrefix}:{order.OrderId}:{payment.PaymentTransactionId}",
                ReceiverBankCode = account?.BankCode, ReceiverAccountNumber = account?.AccountNumber,
                ReceiverAccountHolder = account?.AccountHolder,
                ReceiverAccountProvidedAt = account is null ? null : nowUtc
            };
            payment.RefundTransactions.Add(refundTransaction);
            created.Add(refundTransaction);
            remaining -= amount;
        }
        if (remaining > 0)
        {
            throw new InvalidOperationException("Khoản hoàn vượt số tiền đã thanh toán của đơn đặt trước.");
        }
        return created;
    }

    /// <summary>In-app notification plus a queued email (sent by JOB-09).</summary>
    public static IEnumerable<Notification> Notices(long userId, string title, string content, string recordType,
        long recordId, DateTime nowUtc, string key)
    {
        yield return new Notification
        {
            UserId = userId, Title = title, Content = content, NotificationType = InAppType,
            DeliveryChannel = "InApp", DeliveryStatus = "Sent", SentAt = nowUtc,
            RelatedRecordType = recordType, RelatedRecordId = recordId, PayloadJson = $"{key}:InApp"
        };
        yield return new Notification
        {
            UserId = userId, Title = "[AgriSustain] " + title, Content = content, NotificationType = EmailType,
            DeliveryChannel = "Email", DeliveryStatus = "Pending", SentAt = nowUtc,
            RelatedRecordType = recordType, RelatedRecordId = recordId, PayloadJson = $"{key}:Email"
        };
    }

    private static string Trim(string value) => value.Length <= 500 ? value : value[..500];
}
