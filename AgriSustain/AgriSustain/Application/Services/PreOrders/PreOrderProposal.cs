using AgriSustain.Domain.Entities;

namespace AgriSustain.Application.Services.PreOrders;

/// <summary>
/// Late pre-orders (UC-FAR-05 / UC-RC-09, BR-PRE-07..09). Inside the delivery window (at most 3 days) the Farmer keeps
/// harvested parts for a pre-order without telling the customer. From the day after Giao đến the pre-order is late: the
/// customer may cancel (100%) or take the part kept (shortfall refunded), and the Farmer may propose a day up to
/// Giao đến + 3 to deliver the whole quantity in one shipment (customer answers within 24 hours: wait, take the part,
/// cancel). With no answer, a promised day passed, or Giao đến + 3 passed, the system ships the part kept and refunds
/// the shortfall, or cancels with a 100% refund when nothing was kept.
/// </summary>
public static class PreOrderProposal
{
    /// <summary>The pre-order item and its reservation.</summary>
    public static OrderItem Item(Order order) =>
        order.SellerOrders.SelectMany(x => x.OrderItems).First(x => x.PreOrderReservation is not null);

    /// <summary>Latest moment the customer can answer.</summary>
    public static DateTime ReplyBy(PreOrderReservation reservation) =>
        reservation.ProposedAt!.Value.AddHours(PreOrderRules.ProposalReplyHours);

    /// <summary>Refund the customer would get for the shortfall when taking the part kept now.</summary>
    public static decimal PartialRefund(OrderItem item) =>
        RetailPricing.Money(item.UnitPriceSnapshot * PreOrderAllocation.Need(item));

    /// <summary>
    /// Delivers the part kept: the item shrinks to it, the shortfall is refunded 100%, the campaign's committed
    /// quantity drops and the order goes to Ready to Ship. Returns the refund.
    /// </summary>
    public static decimal ServeKept(Order order, OrderItem item, UserBankAccount? account, long actorUserId,
        DateTime nowUtc, string reason)
    {
        var kept = PreOrderAllocation.Allocated(item);
        var shortfall = item.Quantity - kept;
        decimal refund = 0;
        if (shortfall > 0)
        {
            refund = PreOrderAllocation.Shrink(order, item, kept);
            var campaign = item.PreOrderReservation!.PreOrderCampaign;
            campaign.CommittedYield = Math.Max(0, campaign.CommittedYield - shortfall);
            PreOrderCancellation.AddRefunds(order, refund, reason, "preorder-shortfall", actorUserId, account, nowUtc);
        }
        PreOrderAllocation.Release(order, item, actorUserId, nowUtc);
        return refund;
    }

    /// <summary>Notice asking the customer to choose, sent when the Farmer proposes a late delivery day.</summary>
    public static string ProposalText(Order order, OrderItem item, DateOnly today)
    {
        var reservation = item.PreOrderReservation!;
        var campaign = reservation.PreOrderCampaign;
        var unit = item.UnitSnapshot;
        var kept = PreOrderAllocation.Allocated(item);
        var date = reservation.ProposedDeliveryDate!.Value;
        var late = campaign.DeliveryTo is DateOnly to ? Math.Max(1, date.DayNumber - to.DayNumber) : 1;
        return $"Đơn đặt trước {order.OrderCode} của bạn đã trễ khung giao ({campaign.DeliveryFrom:dd/MM} – {campaign.DeliveryTo:dd/MM/yyyy}). "
            + $"Nông trại hiện có {kept:0.###}/{item.Quantity:0.###} {unit} cho bạn và đề xuất giao đủ {item.Quantity:0.###} {unit} vào ngày {date:dd/MM/yyyy} "
            + $"(chậm {late} ngày so với khung giao)"
            + (string.IsNullOrWhiteSpace(reservation.ProposalNote) ? "." : $", lý do: {reservation.ProposalNote}.")
            + " Bạn có thể: chờ để nhận đủ hàng một lần"
            + (kept > 0 ? $"; nhận ngay {kept:0.###} {unit} và được hoàn {PreOrderRules.Vnd(PartialRefund(item))} phần thiếu" : "")
            + "; hoặc hủy đơn và được hoàn 100%. Vào Đơn đặt trước để chọn trong "
            + $"{PreOrderRules.ProposalReplyHours} giờ. Nếu bạn không chọn, "
            + (kept > 0 ? $"đơn sẽ được giao {kept:0.###} {unit} và hoàn tiền phần thiếu." : "đơn sẽ được hủy và hoàn 100%.");
    }

    /// <summary>Notice that the pre-order is late (sent once, the day after Giao đến).</summary>
    public static string LateText(Order order, OrderItem item, PreOrderCampaign campaign)
    {
        var unit = item.UnitSnapshot;
        var kept = PreOrderAllocation.Allocated(item);
        return $"Đơn đặt trước {order.OrderCode} đã trễ khung giao ({campaign.DeliveryFrom:dd/MM} – {campaign.DeliveryTo:dd/MM/yyyy}), "
            + $"nông trại mới có {kept:0.###}/{item.Quantity:0.###} {unit} cho bạn. Bạn có thể hủy đơn và được hoàn 100%"
            + (kept > 0 ? $", nhận ngay {kept:0.###} {unit} và được hoàn {PreOrderRules.Vnd(PartialRefund(item))} phần thiếu" : "")
            + $", hoặc tiếp tục chờ. Đến hết ngày {PreOrderRules.HardDeadline(campaign):dd/MM/yyyy} nếu vẫn chưa đủ hàng, "
            + (kept > 0 ? $"đơn sẽ được giao {kept:0.###} {unit} và hoàn tiền phần thiếu." : "đơn sẽ được hủy và hoàn 100%.");
    }
}
