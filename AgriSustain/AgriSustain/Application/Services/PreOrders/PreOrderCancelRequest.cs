using AgriSustain.Domain.Entities;

namespace AgriSustain.Application.Services.PreOrders;

/// <summary>
/// UC-RC-09 / UC-RC-04: an allocated pre-order (Ready to Ship) cancelled after the Farmer approves the customer's
/// request. The goods kept for it go back to the campaign's hold (or to ordinary stock once the campaign stopped
/// holding), so they can be allocated to other pre-orders, and the refund follows BR-PRE-05: 90% of the goods plus the
/// whole delivery fee (100% when the campaign was rescheduled after the order or the order is late), the rest kept as
/// compensation for the Farmer.
/// </summary>
public static class PreOrderCancelRequest
{
    public sealed record Outcome(int Percent, decimal Refund, decimal Compensation, long CampaignId);

    /// <summary>The pre-order item of the seller order, with its campaign; null when it is not a pre-order.</summary>
    public static OrderItem? Item(SellerOrder seller) =>
        seller.OrderItems.FirstOrDefault(x => x.PreOrderReservation?.PreOrderCampaign is not null);

    /// <summary>Refund percent and amounts the customer would get if the request is approved today.</summary>
    public static (int Percent, decimal Refund, decimal Compensation) Preview(Order order, OrderItem item,
        DateOnly today)
    {
        var percent = PreOrderRules.RefundPercent(item.PreOrderReservation!.PreOrderCampaign, order.OrderDate, today);
        var (refund, compensation) = PreOrderRules.RefundAmounts(order, percent);
        return (percent, refund, compensation);
    }

    /// <summary>
    /// Cancels the order (all seller orders, history rows), gives the kept goods back, lowers the campaign's committed
    /// quantity and adds the refund requests for Finance Staff.
    /// </summary>
    /// <exception cref="InvalidOperationException">The captured payments cannot cover the refund.</exception>
    public static Outcome Approve(Order order, OrderItem item, UserBankAccount? account, long actorUserId,
        string reason, DateOnly today, DateTime nowUtc)
    {
        var reservation = item.PreOrderReservation!;
        var campaign = reservation.PreOrderCampaign;
        var (percent, refund, compensation) = Preview(order, item, today);
        PreOrderAllocation.Unreserve(item, campaign, nowUtc);
        if (reservation.ReservationStatus == PreOrderAllocation.ReservationAllocated)
        {
            campaign.CommittedYield = Math.Max(0, campaign.CommittedYield - item.Quantity);
            reservation.ReservationStatus = PreOrderRules.ReservationCancelled;
        }
        PreOrderCancellation.Cancel(order, refund, $"{reason} (hoàn {percent}% tiền hàng và phí giao)",
            "preorder-cancel-request", actorUserId, account, nowUtc);
        return new Outcome(percent, refund, compensation, campaign.PreOrderCampaignId);
    }
}
