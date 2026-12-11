using AgriSustain.Domain.Entities;

namespace AgriSustain.Application.Services.PreOrders;

/// <summary>
/// BR-PRE-04 harvest allocation. Paid pre-orders are served in payment order from the crop season's harvest batches
/// that are in stock. Before the last harvest only whole pre-orders are allocated and the queue stops at the first one
/// that does not fit, so nobody is overtaken; at the last harvest the next pre-order may be served in part and every
/// quantity that cannot be served is refunded in full. What the batches still hold afterwards stays ordinary stock.
/// </summary>
public static class PreOrderAllocation
{
    public const string ItemAllocated = "Allocated";
    public const string ReservationAllocated = "Allocated";

    /// <summary>What happened to one pre-order.</summary>
    public enum Outcome
    {
        Full,
        Partial,
        Cancelled,
        Waiting
    }

    public sealed record Decision(Order Order, OrderItem Item, decimal Allocated, decimal Shortfall, Outcome Outcome);

    /// <summary>Quantity already reserved for the item (kept for the customer by a "deliver later" proposal).</summary>
    public static decimal Allocated(OrderItem item) =>
        item.OrderItemBatchAllocations.Where(x => x.AllocationStatus == "Reserved").Sum(x => x.AllocatedQuantity);

    /// <summary>Quantity the pre-order still needs from the harvest.</summary>
    public static decimal Need(OrderItem item) => Math.Max(0, item.Quantity - Allocated(item));

    /// <summary>
    /// Gives back what was kept for the item (a cancelled pre-order): to the campaign's hold while it holds stock,
    /// otherwise to ordinary stock.
    /// </summary>
    public static void Unreserve(OrderItem item, PreOrderCampaign campaign, DateTime nowUtc)
    {
        foreach (var allocation in item.OrderItemBatchAllocations.Where(x => x.AllocationStatus == "Reserved"))
        {
            var batch = allocation.HarvestBatch;
            batch.ReservedQuantity = Math.Max(0, batch.ReservedQuantity - allocation.AllocatedQuantity);
            if (PreOrderRules.HoldsStock(campaign) && batch.PreOrderCampaignId == campaign.PreOrderCampaignId)
            {
                batch.PreOrderHeldQuantity += allocation.AllocatedQuantity;
            }
            else
            {
                batch.AvailableQuantity += allocation.AllocatedQuantity;
            }
            allocation.AllocationStatus = "Released";
            allocation.ReleasedAt = nowUtc;
        }
    }

    /// <summary>Paid pre-orders still waiting, in payment order (then order id).</summary>
    public static IReadOnlyList<(Order Order, OrderItem Item)> Queue(IEnumerable<Order> orders) =>
        orders.Where(x => x.OrderStatus == PreOrderRules.AwaitingHarvest)
            .Select(x => (Order: x, Item: x.SellerOrders.SelectMany(s => s.OrderItems)
                .FirstOrDefault(i => i.PreOrderReservation?.ReservationStatus == PreOrderRules.Confirmed)))
            .Where(x => x.Item is not null)
            .OrderBy(x => x.Order.PaymentTransactions.Where(FinancePaymentRules.IsCaptured)
                .Select(p => p.PaidAt).Min() ?? DateTime.MaxValue)
            .ThenBy(x => x.Order.OrderId)
            .Select(x => (x.Order, x.Item!))
            .ToList();

    /// <summary>
    /// Position of every paid pre-order of the campaign by payment time (1 = paid first). The number stays the same
    /// after earlier pre-orders are allocated or cancelled, so the Farmer can match it with the customer.
    /// </summary>
    public static IReadOnlyDictionary<long, int> PaymentRanks(IEnumerable<Order> orders) =>
        orders.Select(x => (x.OrderId, PaidAt: x.PaymentTransactions.Where(FinancePaymentRules.IsCaptured)
                .Select(p => p.PaidAt).Min()))
            .Where(x => x.PaidAt is not null)
            .OrderBy(x => x.PaidAt).ThenBy(x => x.OrderId)
            .Select((x, index) => (x.OrderId, Rank: index + 1))
            .ToDictionary(x => x.OrderId, x => x.Rank);

    /// <summary>
    /// Plans the allocation without changing anything: how much each queued pre-order receives from
    /// <paramref name="available"/> and how much is short.
    /// </summary>
    public static IReadOnlyList<Decision> Plan(IReadOnlyList<(Order Order, OrderItem Item)> queue, decimal available,
        bool lastHarvest)
    {
        var decisions = new List<Decision>();
        var left = available;
        var stopped = false;
        foreach (var (order, item) in queue)
        {
            var need = Need(item);
            if (!stopped && left >= need)
            {
                decisions.Add(new Decision(order, item, need, 0, Outcome.Full));
                left -= need;
            }
            else if (!lastHarvest)
            {
                stopped = true;
                decisions.Add(new Decision(order, item, 0, 0, Outcome.Waiting));
            }
            else if (left > 0)
            {
                decisions.Add(new Decision(order, item, left, need - left, Outcome.Partial));
                left = 0;
            }
            else if (Allocated(item) > 0)
            {
                // Part of it was already kept for the customer (deliver-later proposal): deliver that part.
                decisions.Add(new Decision(order, item, 0, need, Outcome.Partial));
            }
            else
            {
                decisions.Add(new Decision(order, item, 0, need, Outcome.Cancelled));
            }
        }
        return decisions;
    }

    /// <summary>Quantity of a batch the campaign can allocate: its hold for the campaign plus ordinary stock.</summary>
    public static decimal Usable(HarvestBatch batch, long campaignId) =>
        batch.AvailableQuantity + (batch.PreOrderCampaignId == campaignId ? batch.PreOrderHeldQuantity : 0);

    /// <summary>
    /// Reserves <paramref name="quantity"/> of the item from the batches (oldest harvest first, the quantity kept for
    /// the campaign before ordinary stock), records a Reserve inventory movement for each part and returns the
    /// movements. The item then follows the ordinary fulfilment flow.
    /// </summary>
    public static IReadOnlyList<InventoryMovement> Reserve(Order order, OrderItem item, decimal quantity,
        IReadOnlyList<HarvestBatch> batches, long actorUserId, DateTime nowUtc, DateOnly today)
    {
        var movements = new List<InventoryMovement>();
        var remaining = quantity;
        var sequence = item.OrderItemBatchAllocations.Count;
        var campaignId = item.PreOrderReservation?.PreOrderCampaignId ?? item.PreOrderCampaignId ?? 0;
        foreach (var batch in batches.Where(x => Usable(x, campaignId) > 0))
        {
            if (remaining <= 0)
            {
                break;
            }
            var fromHold = batch.PreOrderCampaignId == campaignId ? Math.Min(remaining, batch.PreOrderHeldQuantity) : 0;
            if (fromHold > 0)
            {
                batch.AllocateHeld(fromHold);
            }
            var fromStock = Math.Min(remaining - fromHold, batch.AvailableQuantity);
            if (fromStock > 0)
            {
                batch.Reserve(fromStock, today);
            }
            var take = fromHold + fromStock;
            var allocation = new OrderItemBatchAllocation
            {
                HarvestBatchId = batch.HarvestBatchId, HarvestBatch = batch, AllocatedQuantity = take,
                AllocationSequence = ++sequence, AllocationStatus = "Reserved", ReservedAt = nowUtc, ExpiresAt = null
            };
            item.OrderItemBatchAllocations.Add(allocation);
            movements.Add(new InventoryMovement
            {
                HarvestBatchId = batch.HarvestBatchId, OrderItemBatchAllocation = allocation,
                RecordedByUserId = actorUserId, MovementType = "Reserve", QuantityChange = -take,
                Reason = $"Phân bổ đặt trước {order.OrderCode}", OccurredAt = nowUtc,
                RequestKey = $"preorder-allocate:{item.OrderItemId}:{batch.HarvestBatchId}"
            });
            item.HarvestBatchId ??= batch.HarvestBatchId;
            remaining -= take;
        }
        if (remaining > 0)
        {
            throw new InvalidOperationException("Lô thu hoạch không còn đủ hàng để phân bổ.");
        }
        return movements;
    }

    /// <summary>
    /// Serves only <paramref name="allocated"/> of the item: quantity, item subtotal, seller order and order amounts
    /// shrink by the goods not delivered (the delivery fee stays, the goods are still shipped).
    /// </summary>
    /// <returns>Amount to refund for the shortfall.</returns>
    public static decimal Shrink(Order order, OrderItem item, decimal allocated)
    {
        var seller = item.SellerOrder ?? order.SellerOrders.Single(x => x.OrderItems.Contains(item));
        var newSubtotal = RetailPricing.Money(item.UnitPriceSnapshot * allocated);
        var difference = item.SubTotal - newSubtotal;
        item.Quantity = allocated;
        item.SubTotal = newSubtotal;
        seller.Subtotal -= difference;
        seller.FinalAmount -= difference;
        order.TotalAmount -= difference;
        order.FinalAmount -= difference;
        return difference;
    }

    /// <summary>
    /// Moves an allocated pre-order to the Farmer's ordinary order list, straight to Ready to Ship: a pre-order needs
    /// no confirmation step, the Farmer committed to it when opening the campaign (seller order history kept).
    /// </summary>
    public static void Release(Order order, OrderItem item, long actorUserId, DateTime nowUtc)
    {
        item.ItemStatus = ItemAllocated;
        item.PreOrderReservation!.ReservationStatus = ReservationAllocated;
        foreach (var seller in order.SellerOrders.Where(x => x.Status == PreOrderRules.AwaitingHarvest))
        {
            seller.OrderStatusHistories.Add(new OrderStatusHistory
            {
                OldStatus = seller.Status, NewStatus = ReadyToShip, OccurredAt = nowUtc, ChangedByUserId = actorUserId,
                Reason = "Đã phân bổ hàng thu hoạch cho đơn đặt trước, sẵn sàng giao"
            });
            seller.Status = ReadyToShip;
        }
        FulfillmentRules.Aggregate(order);
    }

    /// <summary>Seller-order status an allocated pre-order starts from in UC-FAR-06.</summary>
    public const string ReadyToShip = "ReadyToShip";
}
