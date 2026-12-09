using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using AgriSustain.Domain.Entities;
using Microsoft.Extensions.Configuration;

namespace AgriSustain.Application.Services;

public sealed class FulfillmentRules(TimeProvider clock, IConfiguration? configuration = null)
{
    /// <summary>
    /// GBR-38: hours a farm has to confirm or reject a paid retail seller order, counted from payment
    /// (Orders:FarmerConfirmHours, default 48).
    /// </summary>
    public int FarmerConfirmHours =>
        Math.Max(1, configuration?.GetValue("Orders:FarmerConfirmHours", 48) ?? 48);

    /// <summary>
    /// GBR-38: how many hours before the deadline the farm is reminded
    /// (Orders:FarmerConfirmReminderHoursBefore, default 12; 0 turns the reminder off).
    /// </summary>
    public int FarmerConfirmReminderHours =>
        Math.Clamp(
            configuration?.GetValue("Orders:FarmerConfirmReminderHoursBefore", 12) ?? 12,
            0,
            FarmerConfirmHours - 1
        );

    /// <summary>
    /// GBR-38 applies to retail seller orders still waiting for the farm (Pending): not pre-orders, whose deposit
    /// is paid long before harvest, and not B2B contract deliveries.
    /// </summary>
    public static bool HasConfirmDeadline(SellerOrder seller) =>
        seller.Status == "Pending"
        && seller.B2bcontractId is null
        && seller.Order.OrderType == "Retail"
        && !seller.Order.IsPreOrder;

    /// <summary>When the order was paid: the earliest captured payment (its PaidAt, else when it was requested).</summary>
    public static DateTime? PaidAt(SellerOrder seller) =>
        seller
            .Order.PaymentTransactions.Where(x =>
                x.PaymentStatus is "Success" or "Succeeded" or "Paid" or "Completed"
            )
            .Select(x => (DateTime?)(x.PaidAt ?? x.RequestedAt))
            .Min();

    /// <summary>
    /// GBR-38: the time by which the farm must confirm or reject the seller order, or null when no deadline applies
    /// (not a paid retail order waiting for the farm).
    /// </summary>
    public DateTime? ConfirmDeadline(SellerOrder seller) =>
        HasConfirmDeadline(seller) && PaymentSatisfied(seller) && PaidAt(seller) is { } paidAt
            ? paidAt.AddHours(FarmerConfirmHours)
            : null;

    public static bool IsConfirmed(string status) => status is "Confirmed" or "Preparing";

    public static bool IsReady(string status) => status is "ReadyToShip" or "Ready";

    public static bool IsShipping(string status) => status is "Shipping" or "InTransit";

    public static bool IsBeforeShipping(string status) =>
        status is "Pending" or "Confirmed" or "Preparing" or "ReadyToShip" or "Ready";

    public decimal VerifiedPayment(SellerOrder seller)
    {
        var payments = seller.Order.PaymentTransactions.Where(x =>
            x.PaymentStatus is "Success" or "Succeeded" or "Paid" or "Completed"
        );
        return payments.Sum(x =>
            decimal.Max(
                0,
                x.Amount
                    - x.RefundTransactions.Where(r =>
                            r.RefundStatus is "Success" or "Succeeded" or "Completed"
                        )
                        .Sum(r => r.Amount)
            )
        );
    }

    public decimal RequiredPayment(SellerOrder seller)
    {
        if (seller.Order.IsPreOrder)
        {
            if (
                seller
                    .Order.SellerOrders.Where(x => x.Status is not ("Cancelled" or "Rejected"))
                    .SelectMany(x => x.OrderItems)
                    .Any(x => x.PreOrderReservation is null)
            )
            {
                return seller.Order.SellerOrders.Count > 0
                    ? seller
                        .Order.SellerOrders.Where(x => x.Status is not ("Cancelled" or "Rejected"))
                        .Sum(x => x.FinalAmount)
                    : seller.Order.FinalAmount;
            }

            return decimal.Round(
                seller
                    .Order.SellerOrders.Where(x => x.Status is not ("Cancelled" or "Rejected"))
                    .SelectMany(x => x.OrderItems)
                    .Sum(x =>
                        x.Quantity
                        * x.UnitPriceSnapshot
                        * x.PreOrderReservation!.DepositPercentageSnapshot
                        / 100
                    ),
                2
            );
        }

        return seller.Order.SellerOrders.Count > 0
            ? seller
                .Order.SellerOrders.Where(x => x.Status is not ("Cancelled" or "Rejected"))
                .Sum(x => x.FinalAmount)
            : seller.Order.FinalAmount;
    }

    public bool PaymentSatisfied(SellerOrder seller) =>
        RequiredPayment(seller) > 0
        && VerifiedPayment(seller) >= RequiredPayment(seller)
        && seller.Order.PaymentTransactions.Any(x =>
            x.PaymentStatus is "Success" or "Succeeded" or "Paid" or "Completed"
        );

    public bool AllocationsValid(SellerOrder seller)
    {
        var today = DateOnly.FromDateTime(clock.GetUtcNow().AddHours(7).DateTime);
        return seller.OrderItems.Count > 0
            && seller.OrderItems.All(item =>
                item.Quantity > 0
                && item.OrderItemBatchAllocations.Count > 0
                && item.OrderItemBatchAllocations.All(allocation =>
                    allocation.AllocationStatus == "Reserved"
                    && allocation.AllocatedQuantity > 0
                    && (
                        !allocation.ExpiresAt.HasValue
                        || allocation.ExpiresAt > clock.GetUtcNow().UtcDateTime
                    )
                    && allocation.HarvestBatch.ProductId == item.ProductId
                    && allocation.HarvestBatch.IsSaleable(today)
                )
                && item.OrderItemBatchAllocations.Sum(x => x.AllocatedQuantity) == item.Quantity
            )
            && seller
                .OrderItems.SelectMany(x => x.OrderItemBatchAllocations)
                .GroupBy(x => x.HarvestBatchId)
                .All(group =>
                    group.Sum(x => x.AllocatedQuantity)
                    <= group.First().HarvestBatch.ReservedQuantity
                );
    }

    public static string Version(SellerOrder seller)
    {
        string Canonical(decimal value) => value.ToString("0.###", CultureInfo.InvariantCulture);
        string value =
            $"{seller.SellerOrderId}:{seller.Status}:{seller.DeliveredAt:O}:"
            + string.Join(
                "|",
                seller
                    .OrderItems.SelectMany(x => x.OrderItemBatchAllocations)
                    .OrderBy(x => x.OrderItemBatchAllocationId)
                    .Select(x =>
                        $"{x.OrderItemBatchAllocationId}:{x.AllocationStatus}:"
                        + Canonical(x.AllocatedQuantity)
                    )
            )
            + string.Join(
                "|",
                seller
                    .Shipments.OrderBy(x => x.ShipmentId)
                    .Select(x => $"{x.ShipmentId}:{x.ShipmentStatus}")
            );
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    }

    public static void Aggregate(Order parent)
    {
        var statuses = parent.SellerOrders.Select(x => x.Status).ToArray();
        if (statuses.All(x => x is "Cancelled" or "Rejected"))
        {
            parent.OrderStatus = "Cancelled";
        }
        else if (
            statuses.All(x =>
                x is "Delivered" or "Received" or "Completed" or "Cancelled" or "Rejected"
            )
        )
        {
            parent.OrderStatus = "Delivered";
        }
        else if (statuses.Any(x => x is "DeliveryFailed" or "Returned"))
        {
            parent.OrderStatus = "DeliveryFailed";
        }
        else if (statuses.Any(IsShipping))
        {
            parent.OrderStatus = "Shipping";
        }
        else if (statuses.Any(x => IsConfirmed(x) || IsReady(x)))
        {
            parent.OrderStatus = "Processing";
        }
    }
}
