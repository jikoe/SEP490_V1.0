using System.Data;
using AgriSustain.Application.Services;
using AgriSustain.Application.Services.PreOrders;
using AgriSustain.Domain.Entities;
using AgriSustain.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace AgriSustain.Infrastructure.Repositories;

internal static class PreOrderPayoutInvoices
{
    public static async Task PrepareAsync(AgriSustainContext db, long farmerId, CancellationToken ct)
    {
        var candidates = db.SellerOrders.Where(seller =>
            seller.FarmerProfileId == farmerId
            && seller.B2bcontractId == null
            && seller.Order.OrderType == PreOrderRules.OrderType
            && seller.ReceivedAt != null
            && (seller.Status == "Completed" || seller.Status == "Received")
            && !seller.Invoices.Any()
            && seller.OrderItems.Any()
            && !seller.OrderItems.Any(item => item.InvoiceLines.Any()
                || item.OrderItemBatchAllocations.Any(allocation =>
                    allocation.ShipmentItems.Any(shipmentItem => shipmentItem.InvoiceLines.Any())))
        );
        if (!await candidates.AnyAsync(ct))
            return;

        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        await db.FarmerProfiles.FromSqlInterpolated(
                $"SELECT * FROM dbo.FarmerProfile WITH (UPDLOCK,HOLDLOCK) WHERE FarmerProfileId={farmerId}"
            )
            .AsNoTracking()
            .ToListAsync(ct);
        var sellers = await candidates
            .Include(x => x.OrderItems)
            .Include(x => x.Order).ThenInclude(x => x.PaymentTransactions)
            .ThenInclude(x => x.PaymentInvoiceAllocations)
            .AsSplitQuery()
            .ToListAsync(ct);
        var invoices = new List<Invoice>();
        foreach (var seller in sellers)
        {
            var payments = seller.Order.PaymentTransactions
                .Where(payment => payment.PaidAt.HasValue && FarmerPayoutRules.Captured(payment))
                .OrderBy(payment => payment.PaymentTransactionId)
                .ToList();
            // A placed pre-order has one seller. Do not infer a payout split for inconsistent data.
            if (seller.FinalAmount != seller.Order.FinalAmount
                || payments.Sum(payment => payment.Amount) < seller.Order.FinalAmount)
                continue;

            var items = seller.OrderItems.Where(item => item.SubTotal > 0 && item.Quantity > 0).ToList();
            decimal goods = items.Sum(item => item.SubTotal);
            if (goods <= 0 || goods != seller.Subtotal
                || payments.Sum(AvailableAmount) < goods)
                continue;

            var invoice = new Invoice
            {
                SellerOrderId = seller.SellerOrderId,
                InvoiceNumber = $"PRE-PAYOUT-{seller.SellerOrderId}",
                IssuedAt = seller.ReceivedAt!.Value,
                InvoiceStatus = "Draft",
                TotalAmount = goods,
            };
            foreach (var item in items)
            {
                invoice.InvoiceLines.Add(new InvoiceLine
                {
                    OrderItemId = item.OrderItemId,
                    Quantity = item.Quantity,
                    UnitPriceSnapshot = item.UnitPriceSnapshot,
                    LineAmount = item.SubTotal,
                });
            }
            decimal remaining = goods;
            foreach (var payment in payments)
            {
                decimal applied = Math.Min(remaining, AvailableAmount(payment));
                if (applied <= 0)
                    continue;
                invoice.PaymentInvoiceAllocations.Add(new PaymentInvoiceAllocation
                {
                    PaymentTransactionId = payment.PaymentTransactionId,
                    Amount = applied,
                    RequestKey = $"{invoice.InvoiceNumber}:{payment.PaymentTransactionId}",
                    CreatedAt = payment.PaidAt!.Value > invoice.IssuedAt
                        ? payment.PaidAt.Value
                        : invoice.IssuedAt,
                });
                remaining -= applied;
            }
            db.Invoices.Add(invoice);
            invoices.Add(invoice);
        }
        if (invoices.Count > 0)
        {
            await db.SaveChangesAsync(ct);
            foreach (var invoice in invoices)
                invoice.InvoiceStatus = "Paid";
            await db.SaveChangesAsync(ct);
        }
        await transaction.CommitAsync(ct);
    }

    private static decimal AvailableAmount(PaymentTransaction payment) =>
        Math.Max(0, payment.Amount - payment.PaymentInvoiceAllocations.Sum(allocation => allocation.Amount));
}
