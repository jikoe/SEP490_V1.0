namespace AgriSustain.Domain.Entities;

public static class OrderFeedbackRules
{
    /// <summary>
    /// Return policy: hours after delivery during which a RetailCustomer may ask for a refund
    /// (Orders:Returns:RequestWindowHours overrides it through ReturnPolicyRules).
    /// </summary>
    public const int DefaultRequestWindowHours = 48;

    private const string ComplaintItemMarker = "Sản phẩm khiếu nại (dòng hàng #";
    private const string RequestedQuantityMarker = " [yêu cầu hoàn ";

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

    public static bool HasComplaintEligibleItems(
        Order order, DateTime now, int windowHours = DefaultRequestWindowHours) =>
        order.OrderType == "Retail" && order.SellerOrders.SelectMany(seller => seller.OrderItems)
            .Any(item => CanComplain(order, item, now, windowHours));

    /// <summary>
    /// Return policy, per farm part: the line was delivered at most <paramref name="windowHours"/> ago and has no
    /// complaint still being handled. Another farm of the order may still be in progress.
    /// </summary>
    public static bool CanComplain(
        Order order, OrderItem item, DateTime now, int windowHours = DefaultRequestWindowHours) =>
        order.OrderStatus is not ("PendingPayment" or "Cancelled")
        && item.SellerOrder.Status is ("Delivered" or "Completed")
        && item.ItemStatus != "Cancelled"
        && item.Quantity > 0
        && DeliveredAt(item.SellerOrder) is { } deliveredAt
        && deliveredAt <= now && now <= deliveredAt.AddHours(windowHours)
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

    /// <summary>
    /// Return policy: like <see cref="DescribeComplaint(IEnumerable{OrderItem}, string)"/>, and each line also
    /// records the quantity the RetailCustomer asks to have refunded, e.g.
    /// "Sản phẩm khiếu nại (dòng hàng #12): Cà chua [yêu cầu hoàn 2/5 kg]". The marker stays readable for the
    /// farm and Customer Support and is read back by <see cref="RequestedRefundLines"/>.
    /// </summary>
    /// <param name="lines">Complained lines with the requested quantity (0 &lt; quantity ≤ delivered).</param>
    /// <param name="description">RetailCustomer's description.</param>
    public static string DescribeComplaint(
        IEnumerable<(OrderItem Item, decimal Quantity)> lines, string description) =>
        string.Join("\n", lines.OrderBy(line => line.Item.OrderItemId).Select(line =>
            ComplaintItemPrefix(line.Item.OrderItemId)
            + (line.Item.ProductNameSnapshot ?? line.Item.Product.ProductName).ReplaceLineEndings(" ")
            + FormattableString.Invariant(
                $"{RequestedQuantityMarker}{line.Quantity:0.###}/{line.Item.Quantity:0.###}")
            + (string.IsNullOrWhiteSpace(line.Item.UnitSnapshot) ? "" : " " + line.Item.UnitSnapshot)
            + "]"))
        + $"\n\n{description.Trim()}";

    /// <summary>
    /// Return policy: the lines and quantities the RetailCustomer asked to have refunded, read from the complaint
    /// description. A line without a quantity marker (complaints filed before the policy) means its whole
    /// delivered quantity; a complaint without any line reference covers every live line of the seller order.
    /// Quantities are capped at the delivered quantity.
    /// </summary>
    /// <param name="ticket">Complaint about <paramref name="seller"/>.</param>
    /// <param name="seller">Seller order with its lines loaded.</param>
    public static IReadOnlyList<(long OrderItemId, decimal Quantity)> RequestedRefundLines(
        DisputeTicket ticket, SellerOrder seller)
    {
        var live = seller.OrderItems
            .Where(item => item.ItemStatus != "Cancelled" && item.Quantity > 0)
            .ToDictionary(item => item.OrderItemId);
        if (ticket.Description == null
            || !ticket.Description.StartsWith(ComplaintItemMarker, StringComparison.Ordinal))
        {
            return live.Values.OrderBy(item => item.OrderItemId)
                .Select(item => (item.OrderItemId, item.Quantity)).ToList();
        }

        var result = new List<(long OrderItemId, decimal Quantity)>();
        string products = ticket.Description.Replace("\r\n", "\n").Split("\n\n", 2)[0];
        foreach (string line in products.Split('\n'))
        {
            if (!line.StartsWith(ComplaintItemMarker, StringComparison.Ordinal))
            {
                continue;
            }
            int close = line.IndexOf("): ", ComplaintItemMarker.Length, StringComparison.Ordinal);
            if (close < 0
                || !long.TryParse(line.AsSpan(ComplaintItemMarker.Length, close - ComplaintItemMarker.Length),
                    System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture, out long itemId)
                || !live.TryGetValue(itemId, out var item)
                || result.Any(existing => existing.OrderItemId == itemId))
            {
                continue;
            }
            decimal quantity = RequestedQuantity(line) is decimal requested && requested > 0
                ? decimal.Min(requested, item.Quantity)
                : item.Quantity;
            result.Add((itemId, quantity));
        }
        return result;
    }

    /// <summary>
    /// The requested lines cover every live line of the seller order at its whole quantity, so the refund is the
    /// full amount still refundable on the seller order (delivery fee included).
    /// </summary>
    public static bool IsWholeSellerOrder(
        IReadOnlyList<(long OrderItemId, decimal Quantity)> lines, SellerOrder seller) =>
        seller.OrderItems.Where(item => item.ItemStatus != "Cancelled" && item.Quantity > 0)
            .All(item => lines.Any(line => line.OrderItemId == item.OrderItemId
                && line.Quantity >= item.Quantity));

    private static decimal? RequestedQuantity(string line)
    {
        int start = line.LastIndexOf(RequestedQuantityMarker, StringComparison.Ordinal);
        if (start < 0 || !line.EndsWith(']'))
        {
            return null;
        }
        start += RequestedQuantityMarker.Length;
        int slash = line.IndexOf('/', start);
        return slash > start
            && decimal.TryParse(line.AsSpan(start, slash - start),
                System.Globalization.NumberStyles.AllowDecimalPoint,
                System.Globalization.CultureInfo.InvariantCulture, out decimal quantity)
            ? quantity
            : null;
    }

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
