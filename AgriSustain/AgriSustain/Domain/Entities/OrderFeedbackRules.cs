namespace AgriSustain.Domain.Entities;

public static class OrderFeedbackRules
{
    private const string ComplaintItemMarker = "Sản phẩm khiếu nại (dòng hàng #";

    /// <summary>Complaint reason for a parcel the RetailCustomer refuses at the door (GBR-24, UC-RC-06).</summary>
    public const string RefusedAtDeliveryReason = "RefusedAtDelivery";

    public static bool CanReview(Order order, OrderItem item) =>
        IsReceived(order, item)
        && item.ProductReview == null;

    public static bool CanEditReview(Order order, OrderItem item, long userId) =>
        IsReceived(order, item)
        && item.ProductReview?.UserId == userId;

    // Per farm part: in a multi-farm order a received farm's products can be reviewed while another farm is still
    // in progress, so the parent order's status is not required to be Completed.
    private static bool IsReceived(Order order, OrderItem item) =>
        order.OrderStatus != "Cancelled"
        && item.SellerOrder.Status == "Completed"
        && item.SellerOrder.ReceivedAt != null
        && item.Quantity > 0
        && item.ItemStatus != "Cancelled";

    public static bool HasComplaintEligibleItems(Order order, DateTime now) =>
        order.OrderType == "Retail" && order.SellerOrders.SelectMany(seller => seller.OrderItems)
            .Any(item => CanComplain(order, item, now));

    public static bool CanComplain(Order order, OrderItem item, DateTime now) =>
        order.OrderStatus is not ("PendingPayment" or "Cancelled")
        && item.SellerOrder.Status is ("Delivered" or "Completed")
        && item.ItemStatus != "Cancelled"
        && item.Quantity > 0
        && DeliveredAt(item.SellerOrder) is { } deliveredAt
        && deliveredAt <= now && now <= deliveredAt.AddHours(48)
        && !item.SellerOrder.DisputeTickets.Any(ticket =>
            (ticket.IsAwaitingDecision || ticket.TicketStatus == "Reviewing")
            && ConcernsItem(ticket, item.OrderItemId));

    public static bool HasRefusableItems(Order order) =>
        order.OrderType == "Retail" && order.SellerOrders.SelectMany(seller => seller.OrderItems)
            .Any(item => CanRefuseDelivery(order, item));

    /// <summary>
    /// The farm's parcel is out for delivery and the line has never been refused and has no open complaint, so the
    /// RetailCustomer may refuse it at the door with photos (GBR-24). The complaint then follows UC-CS-01.
    /// </summary>
    public static bool CanRefuseDelivery(Order order, OrderItem item) =>
        order.OrderStatus == "Shipping"
        && item.SellerOrder.Status is ("Shipping" or "InTransit")
        && item.ItemStatus != "Cancelled"
        && item.Quantity > 0
        && !item.SellerOrder.DisputeTickets.Any(ticket =>
            (ticket.IsAwaitingDecision || ticket.TicketStatus == "Reviewing"
                || ticket.DisputeReason == RefusedAtDeliveryReason)
            && ConcernsItem(ticket, item.OrderItemId));

    public static string DescribeComplaint(IEnumerable<OrderItem> items, string description) =>
        string.Join("\n", items.OrderBy(item => item.OrderItemId).Select(item =>
            ComplaintItemPrefix(item.OrderItemId)
            + (item.ProductNameSnapshot ?? item.Product.ProductName).ReplaceLineEndings(" ")))
        + $"\n\n{description.Trim()}";

    private static string ComplaintItemPrefix(long itemId) =>
        FormattableString.Invariant($"{ComplaintItemMarker}{itemId}): ");

    private static bool ConcernsItem(DisputeTicket ticket, long itemId)
    {
        // Legacy complaints without an item reference apply to the whole seller order.
        if (ticket.Description == null
            || !ticket.Description.StartsWith(ComplaintItemMarker, StringComparison.Ordinal))
        {
            return true;
        }
        string products = ticket.Description.Replace("\r\n", "\n").Split("\n\n", 2)[0];
        return products.Split('\n').Any(line =>
            line.StartsWith(ComplaintItemPrefix(itemId), StringComparison.Ordinal));
    }

    public static DateTime? DeliveredAt(SellerOrder seller) => seller.DeliveredAt
        ?? seller.OrderStatusHistories.Where(history => history.NewStatus == "Delivered")
            .Select(history => (DateTime?)history.OccurredAt).Max();
}
